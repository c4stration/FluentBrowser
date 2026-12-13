using MessagePack;
using MessagePack.Formatters;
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

    [Key(3)]
    public ObservableCollection<FavoriteWebsite> ContainedFavorites { get; set; } = [];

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

internal sealed class FavoriteWebsiteMessagePackFormatter : IMessagePackFormatter<FavoriteWebsite?>
{
    public void Serialize(
        ref MessagePackWriter writer,
        FavoriteWebsite? value,
        MessagePackSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        writer.WriteArrayHeader(2);
        writer.Write(value.Name);

        if (value.IsFolder)
        {
            options.Resolver
                .GetFormatterWithVerify<ObservableCollection<FavoriteWebsite>>()
                .Serialize(ref writer, value.ContainedFavorites, options);
        }
        else
        {
            writer.Write(value.Url);
        }
    }

    public FavoriteWebsite? Deserialize(
        ref MessagePackReader reader,
        MessagePackSerializerOptions options)
    {
        if (reader.TryReadNil())
            throw new MessagePackSerializationException(
                "A favorite cannot be deserialized from nil.");

        int fieldCount = reader.ReadArrayHeader();

        return fieldCount switch
        {
            2 => DeserializeCompact(ref reader, options),
            4 => DeserializeLegacy(ref reader, options),
            _ => throw new MessagePackSerializationException(
                $"A favorite must contain 2 or 4 fields, but contained {fieldCount}.")
        };
    }

    private static FavoriteWebsite DeserializeCompact(
        ref MessagePackReader reader,
        MessagePackSerializerOptions options)
    {
        string name = reader.ReadString() ?? string.Empty;

        if (reader.NextMessagePackType == MessagePackType.Array)
        {
            ObservableCollection<FavoriteWebsite> containedFavorites = options.Resolver
                .GetFormatterWithVerify<ObservableCollection<FavoriteWebsite>>()
                .Deserialize(ref reader, options) ?? [];

            return new FavoriteWebsite
            {
                Name = name,
                IsFolder = true,
                ContainedFavorites = containedFavorites
            };
        }

        return new FavoriteWebsite
        {
            Name = name,
            Url = reader.ReadString() ?? string.Empty
        };
    }

    private static FavoriteWebsite DeserializeLegacy(
        ref MessagePackReader reader,
        MessagePackSerializerOptions options)
    {
        string name = reader.ReadString() ?? string.Empty;
        string url = reader.ReadString() ?? string.Empty;
        bool isFolder = reader.ReadBoolean();
        ObservableCollection<FavoriteWebsite> containedFavorites = options.Resolver
            .GetFormatterWithVerify<ObservableCollection<FavoriteWebsite>>()
            .Deserialize(ref reader, options) ?? [];

        return new FavoriteWebsite
        {
            Name = name,
            Url = url,
            IsFolder = isFolder,
            ContainedFavorites = containedFavorites
        };
    }
}
