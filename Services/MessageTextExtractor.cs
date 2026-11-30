using Discord;

namespace Coflnet.DiscordBot.Moderation;

/// <summary>Collects every piece of visible text of a message, the model is stored encrypted.</summary>
public static class MessageTextExtractor
{
    private const int MaxComponentDepth = 10;

    public static List<string> ExtraLines(IMessage message, Action<string, Exception>? onSectionError = null)
    {
        var lines = Section("components", () => ComponentLines(message.Components), onSectionError);
        lines.AddRange(Section("stickers", () => StickerLines(message.Stickers), onSectionError));
        lines.AddRange(Section("poll", () => PollLines((message as IUserMessage)?.Poll), onSectionError));
        return lines;
    }

    private static List<string> Section(string name, Func<List<string>> read, Action<string, Exception>? onSectionError)
    {
        try
        {
            return read();
        }
        catch (Exception error)
        {
            onSectionError?.Invoke(name, error);
            return [];
        }
    }

    public static List<string> ComponentLines(IEnumerable<IMessageComponent>? components, int depth = 0)
    {
        var lines = new List<string>();
        if (components == null || depth > MaxComponentDepth)
            return lines;
        foreach (var component in components)
            lines.AddRange(ComponentLine(component, depth));
        return lines;
    }

    private static IEnumerable<string> ComponentLine(IMessageComponent component, int depth) => component switch
    {
        TextDisplayComponent text => [$"[text] {text.Content}"],
        ButtonComponent button => [Join("[button]", button.Label, button.Url)],
        SelectMenuComponent select => SelectLines(select),
        ActionRowComponent row => ComponentLines(row.Components, depth + 1),
        ContainerComponent container => ComponentLines(container.Components, depth + 1),
        SectionComponent section => ComponentLines(section.Components.Append(section.Accessory), depth + 1),
        ThumbnailComponent thumbnail => [Join("[thumbnail]", thumbnail.Description, thumbnail.Media?.Url)],
        FileComponent file => [Join("[file]", file.File?.Url)],
        MediaGalleryComponent gallery => gallery.Items.Select(i => Join("[media]", i.Description, i.Media?.Url)),
        _ => [],
    };

    private static IEnumerable<string> SelectLines(SelectMenuComponent select)
    {
        yield return Join("[select]", select.Placeholder);
        foreach (var option in select.Options ?? [])
            yield return Join("[select option]", option.Label, option.Description);
    }

    public static List<string> StickerLines(IEnumerable<IStickerItem>? stickers) =>
        stickers?.Select(s => $"[sticker] {s.Name}").ToList() ?? [];

    public static List<string> PollLines(Poll? poll)
    {
        if (poll is not { } value)
            return [];
        var lines = new List<string>();
        if (value.Question.Text != null)
            lines.Add($"[poll question] {value.Question.Text}");
        foreach (var answer in value.Answers ?? [])
            lines.Add($"[poll answer] {answer.PollMedia.Text}");
        return lines;
    }

    private static string Join(string label, params string?[] parts) =>
        string.Join(' ', new[] { label }.Concat(parts.Where(p => !string.IsNullOrEmpty(p))));
}
