// SPDX-License-Identifier: GPL-2.0-only
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media.Immutable;
using AmericasLauncher.Services;

namespace AmericasLauncher.Controls;

/// <summary>Read-only, selectable log with ANSI colors (the WPF build's RichTextBox log).</summary>
public sealed partial class AnsiLogBox : ScrollViewer
{
    // Inlines each rendered line takes, oldest first.
    private readonly Queue<int> _lines = new();
    private RunnerLog? _source;
    // The view contains [_first, _next) from the source. Session views can start later than cards.
    private long _first;
    private long _next;
    private readonly Dictionary<Color, IBrush> _brushes = new();
    private readonly SelectableTextBlock _text = new() { TextWrapping = TextWrapping.Wrap };

    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    public static readonly StyledProperty<bool> IsReadOnlyProperty = AvaloniaProperty.Register<AnsiLogBox, bool>(nameof(IsReadOnly), true);
    public bool IsReadOnly { get => GetValue(IsReadOnlyProperty); set => SetValue(IsReadOnlyProperty, value); }

    public AnsiLogBox()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _text.Inlines = new InlineCollection();
        Content = _text;
        _text.AddHandler(PointerReleasedEvent, OpenLinkAt, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty) RefreshLog();
    }

    internal string? RunnerKey => _source?.Key;

    internal bool BindLog(RunnerLog? source, int? tailLines = null)
    {
        if (ReferenceEquals(_source, source) && tailLines == null) return false;
        _source = source;
        _first = _next = source != null && tailLines is int count ? source.TailStart(count) : 0;
        _lines.Clear();
        _text.Inlines!.Clear();
        RefreshLog();
        return true;
    }

    // Export can run between timer ticks or while the card is still catching up.
    internal string Snapshot() =>
        _source == null ? "" : string.Join(Environment.NewLine, _source.Read(_first).Lines.Select(TerminalText.StripControlSequences));

    internal bool RefreshLog() => IsEffectivelyVisible && RenderNextBatch();

    internal bool RenderNextBatch()
    {
        if (_source == null) return false;
        var (first, start, lines) = _source.Read(_next, 80);
        if (lines.Length == 0) return false;

        var followTail = _first == _next || (_text.SelectionStart == _text.SelectionEnd && Offset.Y >= Extent.Height - Viewport.Height - 4);
        var inlines = _text.Inlines!;
        // Only remove lines that this view has already rendered.
        var drop = 0;
        while (_first < first && _first < _next)
        {
            drop += _lines.Dequeue();
            _first++;
        }
        if (drop > 0) inlines.RemoveRange(0, drop);
        _first = Math.Max(first, _first);

        // Every line ends in its own break, so the oldest can go without touching the next one.
        var added = new List<Inline>();
        foreach (var line in lines)
        {
            var before = added.Count;
            AddLine(added, line);
            added.Add(new LineBreak());
            _lines.Enqueue(added.Count - before);
        }
        inlines.AddRange(added);
        _next = start + lines.Length;
        if (followTail) ScrollToEnd();
        return true;
    }

    private void AddLine(List<Inline> inlines, string line)
    {
        var segments = TerminalText.Segments(line).ToArray();
        if (segments.All(s => s.Style == default) && Decorate(inlines, string.Concat(segments.Select(s => s.Text)))) return;
        foreach (var segment in segments) inlines.Add(CreateRun(segment.Text, segment.Style));
    }

    [GeneratedRegex(@"https?://[^\s""'<>]+")]
    private static partial Regex Url();
    [GeneratedRegex(@"\b(error|failed|failure|fatal|exception|not found|cannot|could not)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Problem();
    [GeneratedRegex(@"\b(warning|newer|update available|deprecated)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Notice();
    [GeneratedRegex(@"^(?<label>[A-Z][A-Za-z ]{1,24}):\s(?=\S)")]
    private static partial Regex Label();

    private static string TrimUrl(string url) => url.TrimEnd('.', ',', ')', ';');

    /// <summary>Tints a plain line by what it is. Returns false to leave it as it is.</summary>
    private static bool Decorate(List<Inline> inlines, string text)
    {
        if (text.Length == 0) return false;
        var rest = text;
        string? toneKey = null;
        if (text.StartsWith("> "))
        {
            // A command the launcher ran or you typed: a prompt mark, the command brighter.
            inlines.Add(Tinted("> ", "Accent.Light"));
            toneKey = "Text.Heading";
            rest = text[2..];
        }
        else if (Problem().IsMatch(text)) toneKey = "Status.DangerText";
        else if (Notice().IsMatch(text)) toneKey = "Status.Attention";
        else if (Label().Match(text) is { Success: true } label)
        {
            inlines.Add(Tinted(label.Value, "Text.Tertiary"));
            rest = text[label.Length..];
            toneKey = "Text.Secondary";
        }
        var at = 0;
        foreach (Match m in Url().Matches(rest))
        {
            if (m.Index > at) inlines.Add(Tinted(rest[at..m.Index], toneKey));
            var link = Tinted(TrimUrl(m.Value), "Text.LinkSoft");
            link.TextDecorations = TextDecorations.Underline;
            inlines.Add(link);
            at = m.Index + link.Text!.Length;
        }
        if (at < rest.Length) inlines.Add(Tinted(rest[at..], toneKey));
        return true;
    }

    // Resolved through the run's own place in the tree, so a trimmed line keeps nothing alive.
    private static Run Tinted(string text, string? toneKey)
    {
        var run = new Run(text);
        if (toneKey != null) run[!TextElement.ForegroundProperty] = new DynamicResourceExtension(toneKey);
        return run;
    }

    /// <summary>A click (not a selection) on a link opens it; the text itself stays selectable.</summary>
    private void OpenLinkAt(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || _text.SelectionStart != _text.SelectionEnd) return;
        var hit = _text.TextLayout.HitTestPoint(e.GetPosition(_text));
        if (!hit.IsInside) return;
        var at = 0;
        foreach (var inline in _text.Inlines!)
        {
            var length = inline is Run run ? run.Text?.Length ?? 0 : Environment.NewLine.Length;
            if (hit.TextPosition < at + length)
            {
                if (inline is not Run { TextDecorations: not null, Text: { } url } || !url.StartsWith("http")) return;
                try { ExternalLink.Open(url); } catch { }
                return;
            }
            at += length;
        }
    }

    private Run CreateRun(string text, TerminalText.Style style)
    {
        var run = new Run(text);
        var foreground = style.Foreground;
        if (style.Dim)
        {
            var color = foreground ?? (Foreground as ISolidColorBrush)?.Color ?? Colors.LightGray;
            foreground = Color.FromArgb(160, color.R, color.G, color.B);
        }
        if (foreground is { } fg)
        {
            if (ThemeService.IsLight && style.Background == null) fg = DarkenForLightLog(fg);
            run.Foreground = GetBrush(fg);
        }
        if (style.Background is { } bg) run.Background = GetBrush(bg);
        if (style.Bold) run.FontWeight = FontWeight.Bold;
        if (style.Italic) run.FontStyle = FontStyle.Italic;
        if (style.Underline) run.TextDecorations = TextDecorations.Underline;
        return run;
    }

    // Clamp bright ANSI colors so white/yellow stay legible on the light log.
    private static Color DarkenForLightLog(Color c)
    {
        var lum = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
        if (lum <= 0.45) return c;
        var scale = 0.42 / lum;
        return Color.FromArgb(c.A, (byte)(c.R * scale), (byte)(c.G * scale), (byte)(c.B * scale));
    }

    private IBrush GetBrush(Color color)
    {
        if (_brushes.TryGetValue(color, out var existing)) return existing;
        var brush = new ImmutableSolidColorBrush(color);
        if (_brushes.Count < 512) _brushes[color] = brush;
        return brush;
    }
}
