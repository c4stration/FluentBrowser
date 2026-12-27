using MessagePack;
using SerializerFoundation;
using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Serialization;

namespace FluentBrowser;

[MessagePackObject]
public sealed class FavoriteWebsite : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _url = string.Empty;
    private ImageSource? _favicon;
    private ImageSource? _favicon32;
    private bool _isFolder;
    private RGBColor _folderColor = RGBColor.Default;
    private bool _defaultColors = true;
    private Visibility _dropTargetVisibility = Visibility.Collapsed;

    [Key(0)]
    public string Name
    {
        get => _name;
        set
        {
            if (_name == value)
                return;

            _name = value;
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(Name)));
        }
    }

    [Key(1)]
    public string Url
    {
        get => _url;
        set
        {
            if (_url == value)
                return;

            _url = value;
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(Url)));
        }
    }

    [Key(2)]
    public bool IsFolder
    {
        get => _isFolder;
        set
        {
            if (_isFolder == value)
                return;

            _isFolder = value;
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(IsFolder)));

            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(IsWebsite)));
        }
    }

#pragma warning disable MsgPack101 // The registered FavoriteWebsite formatter writes the color as hexadecimal.
    [Key(3)]
    public RGBColor FolderColor
    {
        get => _folderColor;
        set
        {
            if (!IsFolder || (_folderColor.R == value.R && _folderColor.G == value.G && _folderColor.B == value.B))
                return;
            _folderColor = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FolderColor)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FolderColorBrush)));
        }
    }

#pragma warning restore MsgPack101
    [Key(4)]
    public ObservableCollection<FavoriteWebsite> ContainedFavorites { get; set; } = [];

    [Key(5)]
    public bool DefaultColors
    {
        get => _defaultColors;
        set
        {
            if (!IsFolder || _defaultColors == value) return;
            _defaultColors = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DefaultColors)));
        }
    }

    [IgnoreMember]
    [JsonIgnore]
    public SolidColorBrush FolderColorBrush => new(Windows.UI.Color.FromArgb(255, _folderColor.R, _folderColor.G, _folderColor.B));

    [IgnoreMember]
    [JsonIgnore]
    public Visibility DropTargetVisibility
    {
        get => _dropTargetVisibility;
        set
        {
            if (_dropTargetVisibility == value)
                return;

            _dropTargetVisibility = value;
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(DropTargetVisibility)));
        }
    }

    // i hate winui
    [IgnoreMember]
    [JsonIgnore]
    public bool IsWebsite => !IsFolder;

    [JsonIgnore]
    [IgnoreMember]
    public ImageSource? Favicon
    {
        get => _favicon;
        set
        {
            if (ReferenceEquals(_favicon, value))
                return;

            _favicon = value;
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(Favicon)));
        }
    }

    [JsonIgnore]
    [IgnoreMember]
    public ImageSource? Favicon32
    {
        get => _favicon32;
        set
        {
            if (ReferenceEquals(_favicon32, value))
                return;

            _favicon32 = value;
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(Favicon32)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed partial class FavoriteWebsiteMessagePackFormatterFactory : MessagePackFormatterFactory
{
        #if NET9_0_OR_GREATER
            public override object? CreateFormatter<TWriteBuffer, TReadBuffer>(Type type)
        #else
            public object? CreateFormatter<TWriteBuffer, TReadBuffer>(Type type)
                where TWriteBuffer : struct, IWriteBuffer
                where TReadBuffer : struct, IReadBuffer
        #endif

        => type == typeof(FavoriteWebsite)
            ? new FavoriteWebsiteMessagePackFormatter<TWriteBuffer, TReadBuffer>()
            : null;
}

#pragma warning disable MsgPack104 // String encoding is part of the existing favorites wire format.
internal sealed partial class FavoriteWebsiteMessagePackFormatter<TWriteBuffer, TReadBuffer>
    : IMessagePackFormatter<TWriteBuffer, TReadBuffer, FavoriteWebsite?>
    where TWriteBuffer : struct, IWriteBuffer
    where TReadBuffer : struct, IReadBuffer
{
    private IMessagePackFormatter<TWriteBuffer, TReadBuffer, ObservableCollection<FavoriteWebsite>>
        _favoritesFormatter = null!;

    public void Initialize(MessagePackFormatterResolver resolver)
    {
        _favoritesFormatter = resolver
            .GetFormatter<TWriteBuffer, TReadBuffer, ObservableCollection<FavoriteWebsite>>();
    }

    public void Serialize(
        ref TWriteBuffer buffer,
        ref SerializeState state,
        FavoriteWebsite? value)
    {
        if (value is null)
        {
            buffer.WriteNil();
            return;
        }

        buffer.WriteArrayHeader(value.IsFolder ? (value.DefaultColors ? 3 : 4) : 2);
        buffer.WriteString(value.Name);

        if (value.IsFolder)
        {
            state.Enter();
            try
            {
                _favoritesFormatter.Serialize(
                    ref buffer,
                    ref state,
                    value.ContainedFavorites);
                buffer.WriteBoolean(value.DefaultColors);
                if (!value.DefaultColors)
                    buffer.WriteString($"{value.FolderColor.R:X2}{value.FolderColor.G:X2}{value.FolderColor.B:X2}");
            }
            finally
            {
                state.Exit();
            }
        }
        else
        {
            buffer.WriteString(value.Url);
        }
    }

    public void Deserialize(
        ref TReadBuffer buffer,
        ref DeserializeState state,
        ref FavoriteWebsite? value)
    {
        if (buffer.TryReadNil())
            throw new MessagePackSerializationException(
                "A favorite cannot be deserialized from nil.");

        int fieldCount = buffer.ReadArrayHeader(ref state);

        if (fieldCount == 2)
        {
            string name = buffer.ReadString() ?? string.Empty;

            if (!buffer.TryPeek(out byte nextCode))
                throw new MessagePackSerializationException(
                    "A favorite is missing its URL or child list.");

            if (MessagePackCode.ToMessagePackType(nextCode) == MessagePackType.Array)
            {
                ObservableCollection<FavoriteWebsite> children =
                    DeserializeChildren(ref buffer, ref state);

                value = new FavoriteWebsite
                {
                    Name = name,
                    IsFolder = true,
                    ContainedFavorites = children
                };
            }
            else
            {
                value = new FavoriteWebsite
                {
                    Name = name,
                    Url = buffer.ReadString() ?? string.Empty
                };
            }

            return;
        }

        if (fieldCount == 3)
        {
            string name = buffer.ReadString() ?? string.Empty;
            var children = DeserializeChildren(ref buffer, ref state);
            if (buffer.TryPeek(out byte code) && MessagePackCode.ToMessagePackType(code) == MessagePackType.Boolean)
            {
                bool defaultColors = buffer.ReadBoolean();
                value = new FavoriteWebsite { Name = name, IsFolder = true, ContainedFavorites = children, DefaultColors = defaultColors };
                return;
            }
            string? color = buffer.ReadString();
            RGBColor rgb = RGBColor.Default;
            if (color?.Length == 6 && int.TryParse(color, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out int packed))
                rgb = new RGBColor((byte)(packed >> 16), (byte)(packed >> 8), (byte)packed);
            value = new FavoriteWebsite { Name = name, IsFolder = true, ContainedFavorites = children, DefaultColors = false, FolderColor = rgb };
            return;
        }

        if (fieldCount == 4)
        {
            string name = buffer.ReadString() ?? string.Empty;
            if (buffer.TryPeek(out byte code) && MessagePackCode.ToMessagePackType(code) == MessagePackType.Array)
            {
                var folderChildren = DeserializeChildren(ref buffer, ref state);
                bool defaults = buffer.ReadBoolean();
                string? color = buffer.ReadString();
                RGBColor rgb = RGBColor.Default;
                if (color?.Length == 6 && int.TryParse(color, System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out int packed))
                    rgb = new RGBColor((byte)(packed >> 16), (byte)(packed >> 8), (byte)packed);
                value = new FavoriteWebsite { Name = name, IsFolder = true, ContainedFavorites = folderChildren, DefaultColors = defaults, FolderColor = rgb };
                return;
            }
            string url = buffer.ReadString() ?? string.Empty;
            bool isFolder = buffer.ReadBoolean();
            ObservableCollection<FavoriteWebsite> children =
                DeserializeChildren(ref buffer, ref state);

            value = new FavoriteWebsite
            {
                Name = name,
                Url = url,
                IsFolder = isFolder,
                ContainedFavorites = children
            };
            return;
        }

        throw new MessagePackSerializationException(
            $"A favorite must contain 2 or 4 fields, but contained {fieldCount}.");
    }

    private ObservableCollection<FavoriteWebsite> DeserializeChildren(
        ref TReadBuffer buffer,
        ref DeserializeState state)
    {
        var children = new ObservableCollection<FavoriteWebsite>();
        state.Enter();
        try
        {
            _favoritesFormatter.Deserialize(ref buffer, ref state, ref children);
        }
        finally
        {
            state.Exit();
        }

        return children;
    }
}
#pragma warning restore MsgPack104
