#nullable enable

using Avalonia.Media;
using MajMusic.Core.Models;

namespace MajMusic.Presentation.Views
{
    /// <summary>A catalog completion or a field shortcut shown in the shared search menu.</summary>
    public sealed class SearchSuggestionRow
    {
        private static readonly LibrarySearchField[] Shortcuts =
            [LibrarySearchField.Id, LibrarySearchField.Hash, LibrarySearchField.Tag, LibrarySearchField.Uploader];

        // Outline icons share a 24-unit canvas with the mobile toolbar.
        private static readonly Geometry SearchIcon = Geometry.Parse("M 10,3 A 7,7 0 1 0 10,17 A 7,7 0 1 0 10,3 M 15,15 L 21,21");
        private static readonly Geometry SongIcon = Geometry.Parse("M 8,17 V 6 L 20,3 V 14 M 8,17 A 3,2.4 0 1 1 2,17 A 3,2.4 0 1 1 8,17 M 20,14 A 3,2.4 0 1 1 14,14 A 3,2.4 0 1 1 20,14");
        private static readonly Geometry PenIcon = Geometry.Parse("M 3,20 L 4,15 L 15,4 Q 17,2 19,4 L 20,5 Q 22,7 20,9 L 9,20 Z M 13,6 L 18,11");
        private static readonly Geometry TagIcon = Geometry.Parse("M 3,4 L 12,4 L 21,13 L 13,21 L 3,11 Z M 7,8 L 8,8");
        private static readonly Geometry MicIcon = Geometry.Parse("M 9,6 A 3,3 0 0 1 15,6 V 11 A 3,3 0 0 1 9,11 Z M 5,10 A 7,7 0 0 0 19,10 M 12,17 V 21 M 9,21 H 15");
        private static readonly Geometry PersonIcon = Geometry.Parse("M 16,7 A 4,4 0 1 1 8,7 A 4,4 0 1 1 16,7 M 4,21 C 4,12 20,12 20,21");

        private SearchSuggestionRow(LibrarySearchQuery query, bool shortcut, string fragment)
        {
            Query = query;
            var (label, icon) = query.Field switch
            {
                LibrarySearchField.Title => ("曲名", SongIcon),
                LibrarySearchField.Artist => ("曲师", MicIcon),
                LibrarySearchField.Designer => ("谱师", PenIcon),
                LibrarySearchField.Tag => ("标签", TagIcon),
                LibrarySearchField.Uploader => ("上传人", PersonIcon),
                LibrarySearchField.Id => ("谱面 ID", SearchIcon),
                _ => ("谱面哈希", SearchIcon)
            };
            Label = shortcut ? $"按{label}搜索" : label;
            Icon = shortcut ? SearchIcon : icon;
            var text = shortcut ? query.ToString() : query.Value;
            var comparison = query.Field == LibrarySearchField.Hash ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            var match = -1;
            if (fragment.Length != 0)
            {
                match = shortcut ? text.Length - fragment.Length : text.IndexOf(fragment, comparison);
            }
            Before = match < 0 ? text : text[..match];
            Match = match < 0 ? string.Empty : text.Substring(match, fragment.Length);
            After = match < 0 ? string.Empty : text[(match + fragment.Length)..];
            AccessibleName = text + "，" + Label;
        }

        /// <summary>The expression inserted or submitted on selection.</summary>
        public LibrarySearchQuery Query { get; }
        /// <summary>The field-specific outline glyph.</summary>
        public Geometry Icon { get; }
        /// <summary>The category or shortcut hint.</summary>
        public string Label { get; }
        /// <summary>Text preceding the highlighted fragment.</summary>
        public string Before { get; }
        /// <summary>The match displayed in the original capitalization.</summary>
        public string Match { get; }
        /// <summary>Text following the match.</summary>
        public string After { get; }
        /// <summary>The complete row label for assistive technology.</summary>
        public string AccessibleName { get; }

        /// <inheritdoc />
        public override string ToString() => AccessibleName;

        internal static IReadOnlyList<SearchSuggestionRow> Build(LibrarySearchQuery input, IReadOnlyList<LibrarySearchQuery> matches)
        {
            var rows = matches.Select(match => new SearchSuggestionRow(match, false, input.Value)).ToList();
            if (input.Field is null)
            {
                foreach (var field in Shortcuts)
                {
                    var shortcut = new LibrarySearchQuery(field, input.Value);
                    if (!matches.Any(shortcut.MatchesFilter))
                    {
                        rows.Add(new SearchSuggestionRow(shortcut, true, input.Value));
                    }
                }
            }
            return rows;
        }
    }
}
