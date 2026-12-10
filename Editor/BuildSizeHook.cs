using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace BuildSizeAnalyzer
{
    public class BuildSizeHook : IPostprocessBuildWithReport
    {
        public const string OutputPath = "Library/BuildSizeAnalyzer/last-build.json";

        const string UnknownPath = "(no source asset)";

        public int callbackOrder => int.MaxValue;

        public void OnPostprocessBuild(BuildReport report)
        {
            try
            {
                var data = Collect(report);

                if (data.assets.Count == 0)
                {
                    Debug.LogWarning("Build Size Analyzer: Unity reused cached content and reported no asset sizes, so the last report was kept. Run a clean build to refresh it.");
                    return;
                }

                Save(data);
                Debug.Log($"Build Size Analyzer: saved {data.assets.Count} assets to {OutputPath}");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Build Size Analyzer: could not save the build report. {e}");
            }
        }

        static BuildSizeData Collect(BuildReport report)
        {
            var sizesByPath = new Dictionary<string, Dictionary<string, long>>();

            foreach (var packed in report.packedAssets)
            {
                foreach (var info in packed.contents)
                {
                    var path = string.IsNullOrEmpty(info.sourceAssetPath) ? UnknownPath : info.sourceAssetPath;
                    var type = info.type != null ? info.type.Name : "Unknown";

                    if (!sizesByPath.TryGetValue(path, out var sizesByType))
                    {
                        sizesByType = new Dictionary<string, long>();
                        sizesByPath[path] = sizesByType;
                    }

                    sizesByType.TryGetValue(type, out var size);
                    sizesByType[type] = size + (long)info.packedSize;
                }
            }

            var assets = sizesByPath
                .Select(entry => new AssetSizeEntry
                {
                    path = entry.Key,
                    type = entry.Value.OrderByDescending(t => t.Value).First().Key,
                    size = entry.Value.Values.Sum()
                })
                .OrderByDescending(a => a.size)
                .ThenBy(a => a.path, StringComparer.Ordinal)
                .ToList();

            return new BuildSizeData
            {
                totalSize = report.GetFiles().Sum(f => (long)f.size),
                buildTarget = report.summary.platform.ToString(),
                timestamp = DateTime.UtcNow.ToString("o"),
                assets = assets
            };
        }

        static void Save(BuildSizeData data)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(OutputPath));
            File.WriteAllText(OutputPath, JsonUtility.ToJson(data, true));
        }
    }

    [Serializable]
    public class BuildSizeData
    {
        public long totalSize;
        public string buildTarget;
        public string timestamp;
        public List<AssetSizeEntry> assets = new List<AssetSizeEntry>();
    }

    [Serializable]
    public class AssetSizeEntry
    {
        public string path;
        public string type;
        public long size;
    }
}
