using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace BuildSizeAnalyzer
{
    [Serializable]
    public class BuildSizeData
    {
        public const string FilePath = "Library/BuildSizeAnalyzer/last-build.json";

        public static event Action Saved;

        public long totalSize;
        public string buildTarget;
        public string timestamp;
        public bool hasBuildSizes;
        public List<AssetSizeEntry> assets = new List<AssetSizeEntry>();

        public static BuildSizeData Load(string path = FilePath)
        {
            return File.Exists(path) ? JsonUtility.FromJson<BuildSizeData>(File.ReadAllText(path)) : null;
        }

        public void Save(string path = FilePath)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, JsonUtility.ToJson(this, true));

            if (path == FilePath)
            {
                Saved?.Invoke();
            }
        }
    }

    [Serializable]
    public class AssetSizeEntry
    {
        public string path;
        public string type;
        public long size;
        public long buildSize;
        public List<AssetPart> parts = new List<AssetPart>();
    }

    [Serializable]
    public class AssetPart
    {
        public string file;
        public long offset;
        public long size;
    }
}
