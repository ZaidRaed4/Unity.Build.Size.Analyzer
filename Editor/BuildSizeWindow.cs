using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace BuildSizeAnalyzer
{
    public class BuildSizeWindow : EditorWindow
    {
        const string StylePath = "Packages/com.buildsizeanalyzer.editor/Editor/BuildSizeWindow.uss";
        const string AllTypes = "All types";
        const int MaxListedAssets = 10;
        const string NoReportMessage = "No build report yet. Build your project and the results will show up here.";
        const string BrokenReportMessage = "The last build report could not be read. Build your project again to replace it.";
        const string OldReportNote = "This report is from an older version, so it doesn't say how much of the build each asset takes. To see that, change any asset and build again, or make a clean build.";
        const string NotMeasuredNote = "How much of the build each asset takes couldn't be measured for this build, so assets are sorted by unpacked size.";
        const string Unknown = "-";

        readonly List<AssetSizeEntry> rows = new List<AssetSizeEntry>();

        BuildSizeData data;
        Dictionary<string, List<BuildSizeIssue>> issues = new Dictionary<string, List<BuildSizeIssue>>();

        ToolbarSearchField search;
        DropdownField typeFilter;
        ToolbarToggle onlyIssues;
        VisualElement content;
        Label message;
        Label totalValue;
        Label assetsValue;
        Label unpackedValue;
        Label targetValue;
        Label dateValue;
        Label note;
        Label footer;
        Button fixAll;
        MultiColumnListView list;
        ScrollView details;

        [MenuItem("Window/Analysis/Build Size Analyzer")]
        public static void Open()
        {
            var window = GetWindow<BuildSizeWindow>("Build Size");
            window.minSize = new Vector2(700, 320);
        }

        void OnEnable()
        {
            BuildSizeData.Saved += ReloadAfterBuild;
        }

        void OnDisable()
        {
            BuildSizeData.Saved -= ReloadAfterBuild;
        }

        void ReloadAfterBuild()
        {
            EditorApplication.delayCall += Reload;
        }

        void CreateGUI()
        {
            rootVisualElement.styleSheets.Add(AssetDatabase.LoadAssetAtPath<StyleSheet>(StylePath));

            message = new Label();
            message.AddToClassList("message");
            rootVisualElement.Add(message);

            content = new VisualElement();
            content.AddToClassList("content");
            rootVisualElement.Add(content);

            content.Add(CreateSummary());

            note = new Label();
            note.AddToClassList("note");
            content.Add(note);

            content.Add(CreateToolbar());
            content.Add(CreateList());

            details = new ScrollView();
            details.AddToClassList("details");
            content.Add(details);

            content.Add(CreateFooter());

            Reload();
        }

        VisualElement CreateSummary()
        {
            var summary = new VisualElement();
            summary.AddToClassList("summary");
            totalValue = AddStat(summary, "Build size");
            assetsValue = AddStat(summary, "Assets in build");
            unpackedValue = AddStat(summary, "Assets unpacked");
            targetValue = AddStat(summary, "Target");
            dateValue = AddStat(summary, "Built");
            return summary;
        }

        static Label AddStat(VisualElement parent, string title)
        {
            var stat = new VisualElement();
            stat.AddToClassList("stat");

            var caption = new Label(title);
            caption.AddToClassList("stat-title");
            stat.Add(caption);

            var value = new Label();
            value.AddToClassList("stat-value");
            stat.Add(value);

            parent.Add(stat);
            return value;
        }

        VisualElement CreateToolbar()
        {
            var toolbar = new Toolbar();

            search = new ToolbarSearchField();
            search.AddToClassList("search");
            search.RegisterValueChangedCallback(_ => RefreshRows());
            toolbar.Add(search);

            typeFilter = new DropdownField();
            typeFilter.AddToClassList("type-filter");
            typeFilter.RegisterValueChangedCallback(_ => RefreshRows());
            toolbar.Add(typeFilter);

            onlyIssues = new ToolbarToggle();
            onlyIssues.RegisterValueChangedCallback(_ => RefreshRows());
            toolbar.Add(onlyIssues);

            toolbar.Add(new ToolbarButton(Reload) { text = "Refresh" });
            return toolbar;
        }

        VisualElement CreateFooter()
        {
            var bar = new VisualElement();
            bar.AddToClassList("footer");

            footer = new Label();
            footer.AddToClassList("footer-text");
            bar.Add(footer);

            fixAll = new Button(ConfirmFixAll);
            bar.Add(fixAll);
            return bar;
        }

        VisualElement CreateList()
        {
            list = new MultiColumnListView
            {
                itemsSource = rows,
                fixedItemHeight = 20,
                selectionType = SelectionType.Single,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly
            };
            list.AddToClassList("list");

            list.columns.Add(new Column
            {
                name = "path",
                title = "Asset",
                width = 260,
                minWidth = 120,
                stretchable = true,
                makeCell = MakePathCell,
                bindCell = BindPathCell
            });
            list.columns.Add(CreateTextColumn("type", "Type", 100, false, entry => entry.type));
            list.columns.Add(CreateTextColumn("build", "In build", 80, true, entry => FormatBuildSize(entry.buildSize)));
            list.columns.Add(CreateTextColumn("share", "% of build", 80, true, FormatShare));
            list.columns.Add(CreateTextColumn("size", "Unpacked", 80, true, entry => EditorUtility.FormatBytes(entry.size)));
            list.columns.Add(CreateTextColumn("issues", "Issues", 160, false, FormatIssues));

#if UNITY_6000_0_OR_NEWER
            list.sortingMode = ColumnSortingMode.Custom;
#else
            list.sortingEnabled = true;
#endif
            list.sortColumnDescriptions.Add(new SortColumnDescription("build", SortDirection.Descending));
            list.columnSortingChanged += RefreshRows;
            list.selectionChanged += items => OnSelected(items.FirstOrDefault() as AssetSizeEntry);
            list.itemsChosen += items => Select(items.FirstOrDefault() as AssetSizeEntry);
            return list;
        }

        Column CreateTextColumn(string id, string title, float width, bool isNumber, Func<AssetSizeEntry, string> getText)
        {
            return new Column
            {
                name = id,
                title = title,
                width = width,
                minWidth = 60,
                makeCell = () =>
                {
                    var label = new Label();
                    label.AddToClassList("cell");
                    label.EnableInClassList("cell-number", isNumber);
                    return label;
                },
                bindCell = (element, index) => ((Label)element).text = getText(rows[index])
            };
        }

        static VisualElement MakePathCell()
        {
            var cell = new VisualElement();
            cell.AddToClassList("path-cell");

            var icon = new Image();
            icon.AddToClassList("path-icon");
            cell.Add(icon);

            var label = new Label();
            label.AddToClassList("path-label");
            cell.Add(label);
            return cell;
        }

        void BindPathCell(VisualElement cell, int index)
        {
            var path = rows[index].path;
            cell.tooltip = path;
            cell.Q<Image>().image = AssetDatabase.GetCachedIcon(path);
            cell.Q<Label>().text = path;
        }

        string FormatShare(AssetSizeEntry entry)
        {
            if (!data.hasBuildSizes || data.totalSize <= 0)
                return Unknown;

            var share = 100.0 * entry.buildSize / data.totalSize;
            return share > 0 && share < 0.1 ? "< 0.1%" : $"{share:0.0}%";
        }

        string FormatBuildSize(long size)
        {
            return data.hasBuildSizes ? EditorUtility.FormatBytes(size) : Unknown;
        }

        string FormatIssues(AssetSizeEntry entry)
        {
            return string.Join(", ", GetIssues(entry).Select(i => i.title));
        }

        IReadOnlyList<BuildSizeIssue> GetIssues(AssetSizeEntry entry)
        {
            return issues.TryGetValue(entry.path, out var found) ? (IReadOnlyList<BuildSizeIssue>)found : Array.Empty<BuildSizeIssue>();
        }

        void Reload()
        {
            if (content == null)
                return;

            var problem = NoReportMessage;
            try
            {
                data = BuildSizeData.Load();
            }
            catch (Exception e)
            {
                data = null;
                problem = BrokenReportMessage;
                Debug.LogWarning($"Build Size Analyzer: could not read {BuildSizeData.FilePath}. {e.Message}");
            }

            message.text = problem;
            message.EnableInClassList("hidden", data != null);
            content.EnableInClassList("hidden", data == null);

            if (data == null)
                return;

            issues = BuildSizeRules.Check(data);
            onlyIssues.text = $"Only issues ({issues.Count})";

            totalValue.text = EditorUtility.FormatBytes(data.totalSize);
            assetsValue.text = FormatBuildSize(data.assets.Sum(a => a.buildSize));
            unpackedValue.text = EditorUtility.FormatBytes(data.assets.Sum(a => a.size));
            targetValue.text = data.buildTarget;
            dateValue.text = FormatDate(data.timestamp);
            note.text = data.assets.Any(a => a.parts.Count > 0) ? NotMeasuredNote : OldReportNote;
            note.EnableInClassList("hidden", data.hasBuildSizes);

            var types = data.assets.Select(a => a.type).Distinct().OrderBy(t => t, StringComparer.OrdinalIgnoreCase);
            typeFilter.choices = new[] { AllTypes }.Concat(types).ToList();
            if (!typeFilter.choices.Contains(typeFilter.value))
                typeFilter.SetValueWithoutNotify(AllTypes);

            RefreshRows();
        }

        static string FormatDate(string timestamp)
        {
            return DateTime.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date)
                ? date.ToLocalTime().ToString("g")
                : timestamp;
        }

        void RefreshRows()
        {
            if (data == null)
                return;

            var text = search.value?.Trim() ?? "";
            var type = typeFilter.value;

            rows.Clear();
            rows.AddRange(Sort(data.assets.Where(a =>
                (type == AllTypes || a.type == type) &&
                (!onlyIssues.value || issues.ContainsKey(a.path)) &&
                a.path.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)));

            list.SetSelectionWithoutNotify(Array.Empty<int>());
            list.RefreshItems();
            if (rows.Count > 0)
                list.ScrollToItem(0);
            ShowDetails(null);

            footer.text = $"{rows.Count} of {data.assets.Count} assets, {DescribeSize(rows.Sum(a => a.buildSize), rows.Sum(a => a.size))}";

            var fixableCount = GetShownFixes().Count;
            fixAll.text = $"Fix all ({fixableCount})";
            fixAll.SetEnabled(fixableCount > 0);
        }

        IEnumerable<AssetSizeEntry> Sort(IEnumerable<AssetSizeEntry> entries)
        {
            var sort = list.sortedColumns.FirstOrDefault();
            var descending = sort == null || sort.direction == SortDirection.Descending;
            switch (sort?.columnName)
            {
                case "path":
                    return Order(entries, a => a.path, StringComparer.OrdinalIgnoreCase, descending);
                case "type":
                    return Order(entries, a => a.type, StringComparer.OrdinalIgnoreCase, descending);
                case "issues":
                    return Order(entries, a => GetIssues(a).Count, Comparer<int>.Default, descending);
                case "size":
                    return Order(entries, a => a.size, Comparer<long>.Default, descending);
                default:
                    return Order(entries, a => data.hasBuildSizes ? a.buildSize : a.size, Comparer<long>.Default, descending);
            }
        }

        static IEnumerable<AssetSizeEntry> Order<T>(IEnumerable<AssetSizeEntry> entries, Func<AssetSizeEntry, T> key, IComparer<T> comparer, bool descending)
        {
            return descending ? entries.OrderByDescending(key, comparer) : entries.OrderBy(key, comparer);
        }

        void OnSelected(AssetSizeEntry entry)
        {
            ShowDetails(entry);
            Ping(entry);
        }

        void ShowDetails(AssetSizeEntry entry)
        {
            details.Clear();

            var found = entry != null ? GetIssues(entry) : Array.Empty<BuildSizeIssue>();
            details.EnableInClassList("hidden", found.Count == 0);

            foreach (var issue in found)
            {
                var header = new VisualElement();
                header.AddToClassList("detail-header");
                details.Add(header);

                var title = new Label($"{issue.title}, {DescribeSaving(entry, issue)}");
                title.AddToClassList("detail-title");
                header.Add(title);

                if (issue.applyFix != null)
                    header.Add(new Button(() => Fix(entry, issue)) { text = "Fix" });

                AddDetail(issue.problem, "detail-text");
                AddDetail(issue.fix, "detail-text");
            }
        }

        string DescribeSaving(AssetSizeEntry entry, BuildSizeIssue issue)
        {
            return issue.saving > 0
                ? $"could save up to {DescribeSize(issue.saving * entry.buildSize / entry.size, issue.saving)}"
                : "saving depends on whether you need it";
        }

        string DescribeSize(long buildSize, long unpackedSize)
        {
            var unpacked = $"{EditorUtility.FormatBytes(unpackedSize)} unpacked";
            return data.hasBuildSizes ? $"{EditorUtility.FormatBytes(buildSize)} in the build, {unpacked}" : unpacked;
        }

        void AddDetail(string text, string className)
        {
            var label = new Label(text);
            label.AddToClassList(className);
            details.Add(label);
        }

        void Fix(AssetSizeEntry entry, BuildSizeIssue issue)
        {
            ApplyFixes(new Dictionary<string, List<BuildSizeIssue>> { [entry.path] = new List<BuildSizeIssue> { issue } });

            var index = rows.FindIndex(a => a.path == entry.path);
            if (index < 0)
                return;

            list.SetSelection(index);
            list.ScrollToItem(index);
        }

        void ConfirmFixAll()
        {
            var fixes = GetShownFixes();
            if (EditorUtility.DisplayDialog("Fix all", DescribeFixes(fixes), "Fix", "Cancel"))
                ApplyFixes(fixes);
        }

        void ApplyFixes(Dictionary<string, List<BuildSizeIssue>> fixes)
        {
            BuildSizeFixes.Apply(fixes);
            Reload();
        }

        Dictionary<string, List<BuildSizeIssue>> GetShownFixes()
        {
            return rows
                .Select(a => (a.path, fixes: GetIssues(a).Where(i => i.applyFix != null).ToList()))
                .Where(a => a.fixes.Count > 0)
                .ToDictionary(a => a.path, a => a.fixes);
        }

        static string DescribeFixes(Dictionary<string, List<BuildSizeIssue>> fixes)
        {
            var counts = fixes.Values
                .SelectMany(f => f)
                .GroupBy(i => i.title)
                .Select(g => $"{g.Key}: {g.Count()}");
            var names = fixes.Keys.Take(MaxListedAssets).ToList();
            if (fixes.Count > names.Count)
                names.Add($"and {fixes.Count - names.Count} more");

            return $"This changes the import settings of {fixes.Count} {(fixes.Count == 1 ? "asset" : "assets")}.\n\n" +
                   $"{string.Join("\n", counts)}\n\n" +
                   $"{string.Join("\n", names)}\n\n" +
                   "Unity can't undo this, so commit your project first.";
        }

        static void Ping(AssetSizeEntry entry)
        {
            var asset = LoadAsset(entry);
            if (asset != null)
                EditorGUIUtility.PingObject(asset);
        }

        static void Select(AssetSizeEntry entry)
        {
            var asset = LoadAsset(entry);
            if (asset != null)
                Selection.activeObject = asset;
        }

        static UnityEngine.Object LoadAsset(AssetSizeEntry entry)
        {
            return entry != null ? AssetDatabase.LoadMainAssetAtPath(entry.path) : null;
        }
    }
}
