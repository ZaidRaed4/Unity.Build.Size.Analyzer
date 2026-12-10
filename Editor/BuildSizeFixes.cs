using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace BuildSizeAnalyzer
{
    public static class BuildSizeFixes
    {
        public static void Apply(IReadOnlyDictionary<string, List<BuildSizeIssue>> issuesByPath)
        {
            var changes = new List<string>();

            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var entry in issuesByPath)
                {
                    var fixable = entry.Value.Where(i => i.applyFix != null).ToList();
                    var importer = AssetImporter.GetAtPath(entry.Key);
                    if (importer == null || fixable.Count == 0)
                        continue;

                    foreach (var issue in fixable)
                        issue.applyFix(importer);

                    importer.SaveAndReimport();
                    changes.Add($"{entry.Key}: {string.Join(", ", fixable.Select(i => i.title))}");
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }

            if (changes.Count > 0)
                Debug.Log($"Build Size Analyzer: changed import settings on {changes.Count} {(changes.Count == 1 ? "asset" : "assets")}.\n{string.Join("\n", changes)}");
        }

        internal static void CompressTexture(TextureImporter importer, string platform)
        {
            var settings = GetTextureSettings(importer, platform);
            settings.format = TextureImporterFormat.Automatic;
            if (settings.textureCompression == TextureImporterCompression.Uncompressed)
                settings.textureCompression = TextureImporterCompression.Compressed;
            importer.SetPlatformTextureSettings(settings);
        }

        internal static void UseAstc(TextureImporter importer, string platform)
        {
            var settings = new TextureImporterPlatformSettings();
            GetTextureSettings(importer, platform).CopyTo(settings);
            settings.name = platform;
            settings.overridden = true;
            settings.format = TextureImporterFormat.ASTC_6x6;
            settings.textureCompression = TextureImporterCompression.Compressed;
            importer.SetPlatformTextureSettings(settings);
        }

        internal static void LimitTextureSize(TextureImporter importer, string platform, int maxSize)
        {
            var settings = GetTextureSettings(importer, platform);
            settings.maxTextureSize = maxSize;
            importer.SetPlatformTextureSettings(settings);
        }

        internal static void CompressAudio(AudioImporter importer, string platform)
        {
            var settings = GetAudioSettings(importer, platform);
            settings.compressionFormat = AudioCompressionFormat.Vorbis;

            if (importer.ContainsSampleSettingsOverride(platform))
                importer.SetOverrideSampleSettings(platform, settings);
            else
                importer.defaultSampleSettings = settings;
        }

        internal static TextureImporterFormat GetCompressedFormat(TextureImporter importer, string platform)
        {
            var wasDirty = EditorUtility.IsDirty(importer);
            var original = GetTextureSettings(importer, platform);

            CompressTexture(importer, platform);
            var format = importer.GetAutomaticFormat(platform);
            importer.SetPlatformTextureSettings(original);

            if (!wasDirty)
                EditorUtility.ClearDirty(importer);

            return format;
        }

        internal static TextureImporterPlatformSettings GetTextureSettings(TextureImporter importer, string platform)
        {
            var settings = importer.GetPlatformTextureSettings(platform);
            return settings.overridden ? settings : importer.GetDefaultPlatformTextureSettings();
        }

        internal static AudioImporterSampleSettings GetAudioSettings(AudioImporter importer, string platform)
        {
            return importer.ContainsSampleSettingsOverride(platform)
                ? importer.GetOverrideSampleSettings(platform)
                : importer.defaultSampleSettings;
        }
    }
}
