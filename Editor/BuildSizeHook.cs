using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace BuildSizeAnalyzer
{
    public class BuildSizeHook : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        const string UnknownPath = "(no source asset)";
        const string FailedBuildPath = "Library/BuildSizeAnalyzer/failed-build.json";

        public int callbackOrder => int.MaxValue;

        public void OnPreprocessBuild(BuildReport report)
        {
            EditorApplication.delayCall -= SaveFailedBuild;
            EditorApplication.delayCall += SaveFailedBuild;
        }

        public void OnPostprocessBuild(BuildReport report)
        {
            try
            {
                var data = Collect(report);
                var message = $"Build Size Analyzer: saved {data.assets.Count} assets to {BuildSizeData.FilePath}";

                if (data.assets.Count == 0)
                {
                    var previous = LoadPrevious(data.buildTarget);

                    if (previous == null)
                    {
                        Debug.LogWarning($"Build Size Analyzer: Unity reused cached assets and there are no saved asset sizes for {data.buildTarget}. Run a clean build once to get them.");
                        return;
                    }

                    data.assets = previous.assets;
                    message = "Build Size Analyzer: Unity reused cached assets, so the build size was updated and the asset sizes were kept.";
                }

                data.Save();
                File.Delete(FailedBuildPath);
                Debug.Log(message);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Build Size Analyzer: could not save the build report. {e}");
            }
        }

        static void SaveFailedBuild()
        {
            try
            {
                var report = BuildReport.GetLatestReport();

                if (report == null || (report.summary.result != BuildResult.Failed && report.summary.result != BuildResult.Cancelled))
                {
                    return;
                }

                var data = Collect(report);

                if (data.assets.Count > 0)
                {
                    data.Save(FailedBuildPath);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Build Size Analyzer: could not read the failed build. {e}");
            }
        }

        static BuildSizeData LoadPrevious(string buildTarget)
        {
            return new[] { FailedBuildPath, BuildSizeData.FilePath }
                .Select(path => BuildSizeData.Load(path))
                .FirstOrDefault(data => data != null && data.buildTarget == buildTarget);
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
