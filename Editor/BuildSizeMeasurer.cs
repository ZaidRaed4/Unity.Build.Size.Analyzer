using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BuildSizeAnalyzer
{
    static class BuildSizeMeasurer
    {
        const string DataFolder = "Data/";
        const string ArchiveName = "data.unity3d";
        const string ArchiveSignature = "UnityFS";
        const ulong CompressionMask = 0x3f;
        const ulong InfoAtEndFlag = 0x80;
        const ulong PaddingAfterInfoFlag = 0x200;

        static readonly string[] ZipExtensions = { ".apk", ".aab", ".obb" };
        static readonly Regex SplitName = new Regex(@"^(.+)\.split(\d+)$");

        public static bool Measure(List<AssetSizeEntry> assets, IEnumerable<string> buildFiles)
        {
            var names = new HashSet<string>(assets.SelectMany(a => a.parts).Select(p => p.file));
            var files = new Dictionary<string, Func<double, double>>();

            foreach (var path in buildFiles.Where(File.Exists))
            {
                if (ZipExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
                    AddZip(path, names, files);
                else
                    AddFile(path, names, files);
            }

            if (names.Count == 0 || !names.All(files.ContainsKey))
                return false;

            foreach (var asset in assets)
                asset.buildSize = (long)Math.Round(asset.parts.Sum(p => files[p.file](p.offset + p.size) - files[p.file](p.offset)));

            return true;
        }

        static void AddFile(string path, HashSet<string> names, Dictionary<string, Func<double, double>> files)
        {
            var name = GetDataName(path);
            if (name == ArchiveName)
            {
                using (var stream = File.OpenRead(path))
                    AddArchive(stream, position => position, files);
            }
            else if (name != null && names.Contains(name))
            {
                files[name] = position => position;
            }
        }

        static void AddZip(string path, HashSet<string> names, Dictionary<string, Func<double, double>> files)
        {
            using (var stream = new SmallStepStream(path))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                var entriesByName = zip.Entries
                    .Select(entry => (entry, name: GetDataName(entry.FullName)))
                    .Where(item => item.name != null)
                    .Select(item => (item.entry, item.name, split: SplitName.Match(item.name)))
                    .GroupBy(item => item.split.Success ? item.split.Groups[1].Value : item.name)
                    .Where(group => group.Key == ArchiveName || names.Contains(group.Key));

                foreach (var group in entriesByName)
                {
                    var entries = group
                        .OrderBy(item => item.split.Success ? int.Parse(item.split.Groups[2].Value) : 0)
                        .Select(item => item.entry)
                        .ToList();
                    var map = MeasureEntries(stream, entries);

                    if (group.Key == ArchiveName)
                    {
                        using (var archive = entries[0].Open())
                            AddArchive(archive, map.GetStoredPosition, files);
                    }
                    else
                    {
                        files[group.Key] = map.GetStoredPosition;
                    }
                }
            }
        }

        static string GetDataName(string path)
        {
            var normalized = path.Replace('\\', '/');
            var index = normalized.LastIndexOf(DataFolder, StringComparison.Ordinal);
            return index < 0 ? null : normalized.Substring(index + DataFolder.Length);
        }

        static PositionMap MeasureEntries(Stream zipStream, List<ZipArchiveEntry> entries)
        {
            var map = new PositionMap(0);
            long unpacked = 0;
            long stored = 0;

            foreach (var entry in entries)
            {
                if (entry.CompressedLength != entry.Length)
                    foreach (var point in ReadCompressedPositions(zipStream, entry))
                        map.Add(unpacked + point.unpacked, stored + point.stored);

                unpacked += entry.Length;
                stored += entry.CompressedLength;
                map.Add(unpacked, stored);
            }

            return map;
        }

        static IEnumerable<(long unpacked, long stored)> ReadCompressedPositions(Stream zipStream, ZipArchiveEntry entry)
        {
            var points = new List<(long unpacked, long position)>();
            var buffer = new byte[4 * 1024];
            long unpacked = 0;

            using (var stream = entry.Open())
            {
                while (true)
                {
                    var position = zipStream.Position;
                    var count = stream.Read(buffer, 0, buffer.Length);
                    if (count == 0)
                        break;

                    if (unpacked > 0 && zipStream.Position != position)
                        points.Add((unpacked, position));

                    unpacked += count;
                }
            }

            var start = zipStream.Position - entry.CompressedLength;
            return points.Select(p => (p.unpacked, p.position - start));
        }

        static void AddArchive(Stream stream, Func<double, double> getOuterPosition, Dictionary<string, Func<double, double>> files)
        {
            var reader = new BigEndianReader(stream);
            if (reader.ReadText() != ArchiveSignature)
                return;

            var version = reader.ReadNumber(4);
            reader.ReadText();
            reader.ReadText();
            reader.ReadNumber(8);
            var infoSize = (int)reader.ReadNumber(4);
            var unpackedInfoSize = (int)reader.ReadNumber(4);
            var flags = reader.ReadNumber(4);
            if ((flags & InfoAtEndFlag) != 0)
                return;

            if (version >= 7)
                reader.Align(16);

            var info = reader.ReadBytes(infoSize);
            if ((flags & PaddingAfterInfoFlag) != 0)
                reader.Align(16);

            switch (flags & CompressionMask)
            {
                case 0:
                    break;
                case 2:
                case 3:
                    info = DecompressLz4(info, unpackedInfoSize);
                    break;
                default:
                    return;
            }

            var infoReader = new BigEndianReader(new MemoryStream(info));
            infoReader.ReadBytes(16);

            var blocks = new PositionMap(reader.Position);
            double unpacked = 0;
            double stored = reader.Position;
            for (var count = infoReader.ReadNumber(4); count > 0; count--)
            {
                unpacked += infoReader.ReadNumber(4);
                stored += infoReader.ReadNumber(4);
                infoReader.ReadNumber(2);
                blocks.Add(unpacked, stored);
            }

            for (var count = infoReader.ReadNumber(4); count > 0; count--)
            {
                var offset = infoReader.ReadNumber(8);
                infoReader.ReadNumber(8);
                infoReader.ReadNumber(4);
                files[infoReader.ReadText()] = position => getOuterPosition(blocks.GetStoredPosition(offset + position));
            }
        }

        static byte[] DecompressLz4(byte[] source, int size)
        {
            var result = new byte[size];
            var input = 0;
            var output = 0;

            while (input < source.Length)
            {
                var token = source[input++];
                var literals = ReadLz4Length(source, ref input, token >> 4);
                Buffer.BlockCopy(source, input, result, output, literals);
                input += literals;
                output += literals;
                if (input >= source.Length)
                    break;

                var distance = source[input] | source[input + 1] << 8;
                input += 2;
                for (var length = ReadLz4Length(source, ref input, token & 15) + 4; length > 0; length--, output++)
                    result[output] = result[output - distance];
            }

            return result;
        }

        static int ReadLz4Length(byte[] source, ref int input, int length)
        {
            if (length < 15)
                return length;

            byte next;
            do
            {
                next = source[input++];
                length += next;
            } while (next == 255);

            return length;
        }

        class SmallStepStream : FileStream
        {
            const int MaxStep = 512;

            public SmallStepStream(string path) : base(path, FileMode.Open, FileAccess.Read, FileShare.Read)
            {
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                return base.Read(buffer, offset, Math.Min(count, MaxStep));
            }
        }

        class PositionMap
        {
            readonly List<double> unpacked = new List<double> { 0 };
            readonly List<double> stored;

            public PositionMap(double storedStart)
            {
                stored = new List<double> { storedStart };
            }

            public void Add(double unpackedPosition, double storedPosition)
            {
                if (unpackedPosition <= unpacked[unpacked.Count - 1])
                    return;

                unpacked.Add(unpackedPosition);
                stored.Add(storedPosition);
            }

            public double GetStoredPosition(double position)
            {
                var index = unpacked.BinarySearch(position);
                if (index >= 0)
                    return stored[index];

                index = ~index;
                if (index == unpacked.Count)
                    return stored[index - 1];

                var share = (position - unpacked[index - 1]) / (unpacked[index] - unpacked[index - 1]);
                return stored[index - 1] + share * (stored[index] - stored[index - 1]);
            }
        }

        class BigEndianReader
        {
            readonly Stream stream;

            public BigEndianReader(Stream stream)
            {
                this.stream = stream;
            }

            public long Position { get; private set; }

            public byte[] ReadBytes(int count)
            {
                var bytes = new byte[count];
                for (var done = 0; done < count;)
                {
                    var read = stream.Read(bytes, done, count - done);
                    if (read == 0)
                        throw new EndOfStreamException();

                    done += read;
                }

                Position += count;
                return bytes;
            }

            public ulong ReadNumber(int size)
            {
                return ReadBytes(size).Aggregate(0UL, (value, next) => value << 8 | next);
            }

            public string ReadText()
            {
                var text = new StringBuilder();
                for (var next = ReadBytes(1)[0]; next != 0; next = ReadBytes(1)[0])
                    text.Append((char)next);

                return text.ToString();
            }

            public void Align(int size)
            {
                ReadBytes((int)((size - Position % size) % size));
            }
        }
    }
}
