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
        public List<AssetSizeEntry> assets = new List<AssetSizeEntry>();

        public static BuildSizeData Load()
        {
            return File.Exists(FilePath) ? JsonUtility.FromJson<BuildSizeData>(File.ReadAllText(FilePath)) : null;
        }

        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllText(FilePath, JsonUtility.ToJson(this, true));
            Saved?.Invoke();
        }
    }

    [Serializable]
    public class AssetSizeEntry
    {
        public string path;
        public string type;
        public long size;
    }
}
