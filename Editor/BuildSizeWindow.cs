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
        const string NoReportMessage = "No build report yet. Build your project and the results will show up here.";
        const string BrokenReportMessage = "The last build report could not be read. Build your project again to replace it.";

        readonly List<AssetSizeEntry> rows = new List<AssetSizeEntry>();

        BuildSizeData data;
        Dictionary<string, List<BuildSizeIssue>> issues = new Dictionary<string, List<BuildSizeIssue>>();
        long assetsTotal;

        ToolbarSearchField search;
        DropdownField typeFilter;
        ToolbarToggle onlyIssues;
        VisualElement content;
        Label message;
        Label totalValue;
        Label assetsValue;
        Label targetValue;
        Label dateValue;
        Label footer;
        MultiColumnListView list;
        ScrollView details;

        [MenuItem("Window/Analysis/Build Size Analyzer")]
        public static void Open()
        {
            var window = GetWindow<BuildSizeWindow>("Build Size");
            window.minSize = new Vector2(620, 320);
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
            content.Add(CreateToolbar());
            content.Add(CreateList());

            details = new ScrollView();
            details.AddToClassList("details");
            content.Add(details);

            footer = new Label();
            footer.AddToClassList("footer");
            content.Add(footer);

            Reload();
        }

        VisualElement CreateSummary()
        {
            var summary = new VisualElement();
            summary.AddToClassList("summary");
            totalValue = AddStat(summary, "Total build");
            assetsValue = AddStat(summary, "Assets");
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
            list.columns.Add(CreateTextColumn("size", "Size", 80, true, entry => EditorUtility.FormatBytes(entry.size)));
            list.columns.Add(CreateTextColumn("share", "% of assets", 85, true, FormatShare));
            list.columns.Add(CreateTextColumn("issues", "Issues", 160, false, FormatIssues));

#if UNITY_6000_0_OR_NEWER
            list.sortingMode = ColumnSortingMode.Custom;
#else
            list.sortingEnabled = true;
#endif
            list.sortColumnDescriptions.Add(new SortColumnDescription("size", SortDirection.Descending));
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
            var share = assetsTotal > 0 ? 100.0 * entry.size / assetsTotal : 0;
            return share > 0 && share < 0.1 ? "< 0.1%" : $"{share:0.0}%";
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

            assetsTotal = data.assets.Sum(a => a.size);
            totalValue.text = EditorUtility.FormatBytes(data.totalSize);
            assetsValue.text = EditorUtility.FormatBytes(assetsTotal);
            targetValue.text = data.buildTarget;
            dateValue.text = FormatDate(data.timestamp);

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

            footer.text = $"{rows.Count} of {data.assets.Count} assets, {EditorUtility.FormatBytes(rows.Sum(a => a.size))}";
        }

        IEnumerable<AssetSizeEntry> Sort(IEnumerable<AssetSizeEntry> entries)
        {
            var sort = list.sortedColumns.FirstOrDefault();
            if (sort == null)
                return entries;

            var descending = sort.direction == SortDirection.Descending;
            switch (sort.columnName)
            {
                case "path":
                    return Order(entries, a => a.path, StringComparer.OrdinalIgnoreCase, descending);
                case "type":
                    return Order(entries, a => a.type, StringComparer.OrdinalIgnoreCase, descending);
                case "issues":
                    return Order(entries, a => GetIssues(a).Count, Comparer<int>.Default, descending);
                default:
                    return Order(entries, a => a.size, Comparer<long>.Default, descending);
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
                var saving = issue.saving > 0 ? $"could save about {EditorUtility.FormatBytes(issue.saving)}" : "saving depends on whether you need it";
                AddDetail($"{issue.title}, {saving}", "detail-title");
                AddDetail(issue.problem, "detail-text");
                AddDetail(issue.fix, "detail-text");
            }
        }

        void AddDetail(string text, string className)
        {
            var label = new Label(text);
            label.AddToClassList(className);
            details.Add(label);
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
