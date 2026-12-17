using MessagePack;

namespace FluentBrowser;

internal static class MessagePackData
{
    internal static readonly MessagePackSerializerOptions Options =
        new(MessagePackFormatterFactory.Combine(
            new FavoriteWebsiteMessagePackFormatterFactory(),
            MessagePackFormatterFactory.Default));
}
