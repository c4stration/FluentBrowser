using System.Collections.ObjectModel;

namespace FluentBrowser.Pages;

public sealed partial class AutoCompleteTextBoxPlayground
{
    public ObservableCollection<string> DemoSuggestions { get; } =
    [
        "hai",
        "iie",
        "arigatou",
        "sumimasen",
        "onegai",
        "nani",
        "dare",
        "doko",
        "itsu",
        "dou",
        "watashi",
        "anata",
        "kore",
        "sore",
        "are",
        "koko",
        "soko",
        "asoko",
        "suru",
        "aru",
        "iru",
        "iku",
        "kuru",
        "miru",
        "iu",
        "omou",
        "taberu",
        "nomu",
        "ii",
        "warui",
        "ookii",
        "chiisai",
        "ooi",
        "sukunai",
        "atarashii",
        "furui",
        "kyou",
        "ashita",
        "kinou",
        "ima",
        "jikan",
        "hito",
        "ie",
        "gakkou",
        "mizu",
        "wa",
        "ga",
        "no",
        "ni",
        "o",
        "ringo",
        "lollmaosheisreallyprettythoughloveherfromherheadtotoeicantreallyhaveherthough"
    ];

    public AutoCompleteTextBoxPlayground()
    {
        InitializeComponent();
    }
}