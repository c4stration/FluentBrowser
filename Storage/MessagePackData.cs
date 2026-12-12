using MessagePack;
using MessagePack.Resolvers;

namespace FluentBrowser;

internal static class MessagePackData
{
    internal static readonly MessagePackSerializerOptions Options =
        StandardResolver.Options.WithResolver(
            CompositeResolver.Create(
                [new FavoriteWebsiteMessagePackFormatter()],
                [StandardResolver.Instance]))
        .WithSecurity(
            MessagePackSecurity.UntrustedData);
}