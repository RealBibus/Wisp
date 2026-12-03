using System.Collections.Generic;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using GoPing.Services;

namespace GoPing.Avalonia;

/// <summary>
/// Renders message text with clickable @mentions and links. Plain text goes into
/// Runs so wrapping works as usual; mentions and links become inline hit-testable
/// elements that invoke the commands on the message's view model.
/// </summary>
// ReSharper disable once ClassNeverInstantiated.Global
public class MessageTextBehavior
{
    public static readonly AttachedProperty<IReadOnlyList<MessageSegment>?> SegmentsProperty =
        AvaloniaProperty.RegisterAttached<MessageTextBehavior, TextBlock, IReadOnlyList<MessageSegment>?>("Segments");

    public static readonly AttachedProperty<ICommand?> MentionCommandProperty =
        AvaloniaProperty.RegisterAttached<MessageTextBehavior, TextBlock, ICommand?>("MentionCommand");

    public static readonly AttachedProperty<ICommand?> LinkCommandProperty =
        AvaloniaProperty.RegisterAttached<MessageTextBehavior, TextBlock, ICommand?>("LinkCommand");

    public static readonly AttachedProperty<IBrush?> LinkBrushProperty =
        AvaloniaProperty.RegisterAttached<MessageTextBehavior, TextBlock, IBrush?>("LinkBrush");

    static MessageTextBehavior()
    {
        SegmentsProperty.Changed.AddClassHandler<TextBlock>((block, _) => Rebuild(block));
        // The XAML binds LinkBrush after Segments, so the first rebuild can run
        // with a null brush; rebuild again once the brush binding arrives (and on
        // theme switches) so link tokens never keep a wrong/missing foreground.
        LinkBrushProperty.Changed.AddClassHandler<TextBlock>((block, _) => Rebuild(block));
    }

    public static void SetSegments(TextBlock block, IReadOnlyList<MessageSegment>? value) => block.SetValue(SegmentsProperty, value);
    public static IReadOnlyList<MessageSegment>? GetSegments(TextBlock block) => block.GetValue(SegmentsProperty);

    public static void SetMentionCommand(TextBlock block, ICommand? value) => block.SetValue(MentionCommandProperty, value);
    public static ICommand? GetMentionCommand(TextBlock block) => block.GetValue(MentionCommandProperty);

    public static void SetLinkCommand(TextBlock block, ICommand? value) => block.SetValue(LinkCommandProperty, value);
    public static ICommand? GetLinkCommand(TextBlock block) => block.GetValue(LinkCommandProperty);

    public static void SetLinkBrush(TextBlock block, IBrush? value) => block.SetValue(LinkBrushProperty, value);
    public static IBrush? GetLinkBrush(TextBlock block) => block.GetValue(LinkBrushProperty);

    private static void Rebuild(TextBlock block)
    {
        // Never let a binding/rebuild failure break the whole message template.
        try
        {
            InlineCollection inlines = block.Inlines ??= new InlineCollection();
            inlines.Clear();
            IReadOnlyList<MessageSegment>? segments = GetSegments(block);
            if (segments is null || segments.Count == 0)
            {
                // Fall back to the plain binding value set in XAML, if any.
                return;
            }

            foreach (MessageSegment segment in segments)
            {
                if (segment.Kind == "mention")
                {
                    TextBlock mention = CreateToken(block, GetLinkBrush(block));
                    mention.Text = segment.Text;
                    mention.PointerPressed += (_, e) =>
                    {
                        GetMentionCommand(block)?.Execute(segment.Value);
                        e.Handled = true;
                    };
                    inlines.Add(new InlineUIContainer(mention));
                }
                else if (segment.Kind == "link")
                {
                    TextBlock link = CreateToken(block, GetLinkBrush(block));
                    link.Text = ShortenLink(segment.Text);
                    ToolTip.SetTip(link, segment.Value);
                    link.PointerPressed += (_, e) =>
                    {
                        GetLinkCommand(block)?.Execute(segment.Value);
                        e.Handled = true;
                    };
                    inlines.Add(new InlineUIContainer(link));
                }
                else
                {
                    inlines.Add(new Run(segment.Text));
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Message text rebuild failed: " + ex.Message);
            block.Text = string.Empty;
        }
    }

    private static TextBlock CreateToken(TextBlock host, IBrush? brush)
    {
        return new TextBlock
        {
            // A child of an InlineUIContainer does not inherit the host's
            // Foreground; fall back to it when the LinkBrush binding is not
            // resolved yet, otherwise the token renders white-on-white.
            Foreground = brush ?? host.Foreground,
            Cursor = new Cursor(StandardCursorType.Hand),
            TextDecorations = TextDecorations.Underline,
            // Wrap with the bubble instead of overflowing it: a long link must not
            // push the token out of the visible bubble (which read as "empty bubble").
            TextWrapping = TextWrapping.Wrap,
        };
    }

    private static string ShortenLink(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed)) return url;
        string display = parsed.Host + (parsed.PathAndQuery == "/" ? string.Empty : parsed.PathAndQuery);
        return display.Length <= 48 ? display : display[..47] + "…";
    }
}
