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

                data.Save();
                Debug.Log($"Build Size Analyzer: saved {data.assets.Count} assets to {BuildSizeData.FilePath}");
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
                totalSize = report.GetFiles().Where(f => IsShipped(f.path)).Sum(f => (long)f.size),
                buildTarget = report.summary.platform.ToString(),
                timestamp = DateTime.UtcNow.ToString("o"),
                assets = assets
            };
        }

        static bool IsShipped(string path)
        {
            var fullPath = Path.GetFullPath(path);
            return !IsInside(fullPath, "Library")
                && !IsInside(fullPath, "Temp")
                && fullPath.IndexOf("DontShipIt", StringComparison.OrdinalIgnoreCase) < 0
                && fullPath.IndexOf("DoNotShip", StringComparison.OrdinalIgnoreCase) < 0
                && !fullPath.EndsWith(".symbols.zip", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsInside(string fullPath, string projectFolder)
        {
            return fullPath.StartsWith(Path.GetFullPath(projectFolder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
    }
}
