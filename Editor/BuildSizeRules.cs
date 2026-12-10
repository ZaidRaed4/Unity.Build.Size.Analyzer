using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace BuildSizeAnalyzer
{
    public class BuildSizeIssue
    {
        public string title;
        public string problem;
        public string fix;
        public long saving;
        public Action<AssetImporter> applyFix;
    }

    public static class BuildSizeRules
    {
        const long MinAssetSize = 50 * 1024;
        const long MaxResourceSize = 1024 * 1024;
        const int MaxTextureSize = 2048;
        const float MinClipLength = 2;
        const GraphicsFormat AstcFormat = GraphicsFormat.RGBA_ASTC6X6_UNorm;
        static readonly string[] HdrExtensions = { ".exr", ".hdr" };

        public static Dictionary<string, List<BuildSizeIssue>> Check(BuildSizeData data)
        {
            var platform = GetPlatformName(data.buildTarget);
            var issues = new Dictionary<string, List<BuildSizeIssue>>();
            var assets = data.assets
                .Where(a => a.size >= MinAssetSize && a.path.StartsWith("Assets/", StringComparison.Ordinal) && File.Exists(a.path))
                .ToList();

            foreach (var asset in assets)
            {
                var importer = AssetImporter.GetAtPath(asset.path);
                if (importer is TextureImporter texture)
                {
                    Add(issues, asset, CheckTextureCompression(asset, texture, platform));
                    Add(issues, asset, CheckTextureSize(asset, texture, platform));
                    Add(issues, asset, CheckSpriteMipmaps(asset, texture));
                }
                else if (importer is AudioImporter audio)
                {
                    Add(issues, asset, CheckAudioCompression(asset, audio, platform));
                }

                Add(issues, asset, CheckResources(asset));
            }

            foreach (var copies in FindDuplicates(assets))
                foreach (var copy in copies.Skip(1))
                    Add(issues, copy, CreateDuplicateIssue(copy, copies[0]));

            return issues;
        }

        static void Add(Dictionary<string, List<BuildSizeIssue>> issues, AssetSizeEntry asset, BuildSizeIssue issue)
        {
            if (issue == null)
                return;

            if (!issues.TryGetValue(asset.path, out var list))
            {
                list = new List<BuildSizeIssue>();
                issues[asset.path] = list;
            }

            list.Add(issue);
        }

        static string GetPlatformName(string buildTarget)
        {
            if (!Enum.TryParse(buildTarget, out BuildTarget target))
                target = EditorUserBuildSettings.activeBuildTarget;

            return NamedBuildTarget.FromBuildTargetGroup(BuildPipeline.GetBuildTargetGroup(target)).TargetName;
        }

        static BuildSizeIssue CheckTextureCompression(AssetSizeEntry asset, TextureImporter importer, string platform)
        {
            if (importer.filterMode == FilterMode.Point)
                return null;

            var currentFormat = importer.GetAutomaticFormat(platform);
            var current = ToGraphicsFormat(currentFormat);
            var isCompressed = GraphicsFormatUtility.IsCompressedFormat(current);
            var bytesPerPixel = GraphicsFormatUtility.GetBlockSize(current);
            if (!isCompressed && bytesPerPixel < 2)
                return null;

            var target = GetCompressedFormat(importer, platform);
            if (!GraphicsFormatUtility.IsCompressedFormat(target))
                return null;

            var isFlat = importer.textureShape == TextureImporterShape.Texture2D;
            var size = GetImportedSize(importer, GetMaxSize(importer, platform));
            var hasMipmaps = importer.mipmapEnabled;
            var canCompress = !isFlat || CanCompress(target, size, hasMipmaps);
            var compressedBytesPerPixel = GetCompressedBytesPerPixel(target);

            if (canCompress)
            {
                if (isCompressed)
                    return null;

                return new BuildSizeIssue
                {
                    title = "Uncompressed texture",
                    problem = $"Stored as {currentFormat}, which takes about {bytesPerPixel / compressedBytesPerPixel:0.#} times the space of a compressed texture.",
                    fix = "Choose a compressed format in the texture's import settings.",
                    saving = (long)(asset.size * (1 - compressedBytesPerPixel / bytesPerPixel)),
                    applyFix = i => BuildSizeFixes.CompressTexture((TextureImporter)i, platform)
                };
            }

            var isAndroid = platform == NamedBuildTarget.Android.TargetName;
            var isHdr = GraphicsFormatUtility.IsHDRFormat(current) || HdrExtensions.Contains(Path.GetExtension(asset.path).ToLowerInvariant());
            var canUseAstc = isAndroid && !isHdr && CanCompress(AstcFormat, size, hasMipmaps);
            if (canUseAstc)
                compressedBytesPerPixel = GetCompressedBytesPerPixel(AstcFormat);

            var compressedSize = size.x * size.y * compressedBytesPerPixel * (hasMipmaps ? 4.0 / 3 : 1);
            var issue = new BuildSizeIssue
            {
                title = "Uncompressed texture",
                problem = $"{(isCompressed ? "Compression is on, but" : "Compression is off, and")} Unity can't compress {size.x} x {size.y}{(IsEtc1(target) ? " as ETC" : "")}{(hasMipmaps ? " with mipmaps" : "")}.",
                saving = Math.Max(0, asset.size - (long)compressedSize)
            };

            if (canUseAstc)
            {
                issue.fix = "Use ASTC for this texture on Android, which works at any size. Check that it still looks good.";
                issue.applyFix = i => BuildSizeFixes.UseAstc((TextureImporter)i, platform);
            }
            else
            {
                issue.fix = DescribeSizeFix(target, hasMipmaps, isAndroid && !isHdr) + (isCompressed ? "" : " Then choose a compressed format.");
            }

            return issue;
        }

        static string DescribeSizeFix(GraphicsFormat format, bool hasMipmaps, bool supportsAstc)
        {
            if (hasMipmaps && supportsAstc)
                return "Turn off Generate Mipmaps if you don't need them, so ASTC can compress it. Or make both sides powers of two.";

            if (hasMipmaps)
                return IsEtc1(format)
                    ? "Make both sides powers of two."
                    : "Turn off Generate Mipmaps and make both sides multiples of 4, or make both sides powers of two.";

            return $"Resize the image so both sides are {(IsEtc1(format) ? "powers of two" : "multiples of 4")}.";
        }

        static BuildSizeIssue CheckTextureSize(AssetSizeEntry asset, TextureImporter importer, string platform)
        {
            if (importer.textureShape != TextureImporterShape.Texture2D)
                return null;

            var size = GetImportedSize(importer, GetMaxSize(importer, platform));
            var longest = Mathf.Max(size.x, size.y);
            if (longest <= MaxTextureSize)
                return null;

            var scale = (double)MaxTextureSize / longest;
            var issue = new BuildSizeIssue
            {
                title = "Oversized texture",
                problem = $"Imported at {size.x} x {size.y}.",
                saving = (long)(asset.size * (1 - scale * scale))
            };

            var target = GetCompressedFormat(importer, platform);
            var limited = GetImportedSize(importer, MaxTextureSize);
            if (CanCompress(target, size, false) && !CanCompress(target, limited, false))
            {
                issue.problem += $" Lowering Max Size would make it {limited.x} x {limited.y}, which Unity can't compress.";
                issue.fix = $"Resize the image to fit inside {MaxTextureSize} x {MaxTextureSize} with both sides multiples of 4, unless it needs the extra detail.";
                return issue;
            }

            issue.fix = $"Lower Max Size to {MaxTextureSize} or less, unless it needs the extra detail.";
            issue.applyFix = i => BuildSizeFixes.LimitTextureSize((TextureImporter)i, platform, MaxTextureSize);
            return issue;
        }

        static BuildSizeIssue CheckSpriteMipmaps(AssetSizeEntry asset, TextureImporter importer)
        {
            if (importer.textureType != TextureImporterType.Sprite || !importer.mipmapEnabled)
                return null;

            return new BuildSizeIssue
            {
                title = "Mipmaps on sprite",
                problem = "Mipmaps add about a third to the size, and UI sprites rarely need them.",
                fix = "Turn off Generate Mipmaps, unless the sprite is often drawn much smaller than its full size.",
                saving = asset.size / 4,
                applyFix = i => ((TextureImporter)i).mipmapEnabled = false
            };
        }

        static BuildSizeIssue CheckAudioCompression(AssetSizeEntry asset, AudioImporter importer, string platform)
        {
            if (BuildSizeFixes.GetAudioSettings(importer, platform).compressionFormat != AudioCompressionFormat.PCM)
                return null;

            var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(asset.path);
            if (clip == null || clip.length < MinClipLength)
                return null;

            var uncompressedSize = (long)clip.samples * clip.channels * 2;
            if (asset.size < uncompressedSize / 2)
                return null;

            return new BuildSizeIssue
            {
                title = "Uncompressed audio",
                problem = $"A {clip.length:0.#} second clip stored as uncompressed PCM.",
                fix = "Set Compression Format to Vorbis in the clip's import settings.",
                saving = asset.size * 4 / 5,
                applyFix = i => BuildSizeFixes.CompressAudio((AudioImporter)i, platform)
            };
        }

        static BuildSizeIssue CheckResources(AssetSizeEntry asset)
        {
            if (asset.size < MaxResourceSize || asset.path.IndexOf("/Resources/", StringComparison.OrdinalIgnoreCase) < 0)
                return null;

            return new BuildSizeIssue
            {
                title = "Large file in Resources",
                problem = "Everything in a Resources folder goes into the build, even if nothing uses it.",
                fix = "Delete it if it's unused, or move it out of Resources if you don't load it with Resources.Load."
            };
        }

        static BuildSizeIssue CreateDuplicateIssue(AssetSizeEntry copy, AssetSizeEntry original)
        {
            return new BuildSizeIssue
            {
                title = "Duplicate file",
                problem = $"The same file is also in the build as {original.path}.",
                fix = "Use one file everywhere and delete the other, unless they need different import settings.",
                saving = copy.size
            };
        }

        static IEnumerable<List<AssetSizeEntry>> FindDuplicates(List<AssetSizeEntry> assets)
        {
            return assets
                .GroupBy(a => new FileInfo(a.path).Length)
                .Where(sameLength => sameLength.Count() > 1)
                .SelectMany(sameLength => sameLength.GroupBy(a => HashFile(a.path)))
                .Select(sameContent => sameContent.ToList())
                .Where(copies => copies.Count > 1);
        }

        static string HashFile(string path)
        {
            using (var md5 = MD5.Create())
            using (var stream = File.OpenRead(path))
                return BitConverter.ToString(md5.ComputeHash(stream));
        }

        static GraphicsFormat GetCompressedFormat(TextureImporter importer, string platform)
        {
            var format = ToGraphicsFormat(importer.GetAutomaticFormat(platform));
            return importer.filterMode == FilterMode.Point || GraphicsFormatUtility.IsCompressedFormat(format)
                ? format
                : ToGraphicsFormat(BuildSizeFixes.GetCompressedFormat(importer, platform));
        }

        static GraphicsFormat ToGraphicsFormat(TextureImporterFormat format)
        {
            return GraphicsFormatUtility.GetGraphicsFormat((TextureFormat)format, false);
        }

        static double GetCompressedBytesPerPixel(GraphicsFormat format)
        {
            var blockPixels = GraphicsFormatUtility.GetBlockWidth(format) * GraphicsFormatUtility.GetBlockHeight(format);
            return (double)GraphicsFormatUtility.GetBlockSize(format) / blockPixels;
        }

        static bool CanCompress(GraphicsFormat format, Vector2Int size, bool hasMipmaps)
        {
            if (!GraphicsFormatUtility.IsCompressedFormat(format))
                return false;

            if (hasMipmaps || IsEtc1(format))
                return Mathf.IsPowerOfTwo(size.x) && Mathf.IsPowerOfTwo(size.y);

            return GraphicsFormatUtility.IsASTCFormat(format) || size.x % 4 == 0 && size.y % 4 == 0;
        }

        static bool IsEtc1(GraphicsFormat format)
        {
            return format == GraphicsFormat.RGB_ETC_UNorm;
        }

        static int GetMaxSize(TextureImporter importer, string platform)
        {
            return BuildSizeFixes.GetTextureSettings(importer, platform).maxTextureSize;
        }

        static Vector2Int GetImportedSize(TextureImporter importer, int maxSize)
        {
            importer.GetSourceTextureWidthAndHeight(out var width, out var height);

            var scale = (float)maxSize / Mathf.Max(width, height, 1);
            if (scale < 1)
            {
                width = Mathf.Max(1, Mathf.RoundToInt(width * scale));
                height = Mathf.Max(1, Mathf.RoundToInt(height * scale));
            }

            return new Vector2Int(ApplyNpotScale(width, importer.npotScale), ApplyNpotScale(height, importer.npotScale));
        }

        static int ApplyNpotScale(int size, TextureImporterNPOTScale npotScale)
        {
            if (Mathf.IsPowerOfTwo(size))
                return size;

            switch (npotScale)
            {
                case TextureImporterNPOTScale.ToNearest:
                    return Mathf.ClosestPowerOfTwo(size);
                case TextureImporterNPOTScale.ToLarger:
                    return Mathf.NextPowerOfTwo(size);
                case TextureImporterNPOTScale.ToSmaller:
                    return Mathf.NextPowerOfTwo(size) / 2;
                default:
                    return size;
            }
        }
    }
}
