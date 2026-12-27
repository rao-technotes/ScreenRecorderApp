using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace ScreenRecorderApp;

/// <summary>One row in the picker: a link, its label and whether it is ticked.</summary>
public sealed class PickItem : INotifyPropertyChanged
{
    private bool _isChecked;

    public PickItem(Uri url, string title, bool isChecked)
    {
        Url = url;
        Title = title;
        _isChecked = isChecked;
    }

    public Uri Url { get; }
    public string Title { get; }
    public string Address => Url.ToString();

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value)
                return;
            _isChecked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Lets the user tick which of a page's links to record; likely videos start ticked.</summary>
public partial class LinkPickerWindow : Window
{
    private readonly List<PickItem> _items = new();
    private readonly ICollectionView _view;

    public LinkPickerWindow(Uri page, LinkSearchResult result)
    {
        InitializeComponent();

        if (result.PageHasVideo)
            _items.Add(new PickItem(page, "▶  This page itself (a video was detected on it)", true));

        _items.AddRange(result.Links.Select(l =>
            new PickItem(l.Url, string.IsNullOrWhiteSpace(l.Text) ? l.Url.AbsolutePath : l.Text, l.LooksLikeVideo)));

        LinksListBox.ItemsSource = _items;
        _view = CollectionViewSource.GetDefaultView(_items);

        PageTextBlock.Text = string.IsNullOrWhiteSpace(result.PageTitle) ? page.ToString() : result.PageTitle;
        int likely = result.Links.Count(l => l.LooksLikeVideo);
        NoteTextBlock.Text = result.Links.Count == 0
            ? "No links were found. The page may build its list only after you sign in or click something."
            : $"{result.Links.Count} links found; {likely} look like videos and are ticked. " +
              (result.MediaSeen.Count > 0 ? $"Video traffic was seen on the page itself ({result.MediaSeen.Count} stream(s)). " : "") +
              "Untick anything that isn't a lesson.";

        SourceInitialized += (_, _) =>
        {
            if (FindResource("MaterialDesign.Brush.Primary.Dark") is SolidColorBrush brush)
                TitleBarHelper.Apply(this, brush.Color);
        };
        UpdateCount();
    }

    /// <summary>The ticked links, in page order.</summary>
    public IReadOnlyList<Uri> Selected => _items.Where(i => i.IsChecked).Select(i => i.Url).ToList();

    private void UpdateCount()
    {
        int n = _items.Count(i => i.IsChecked);
        CountTextBlock.Text = $"{n} selected";
        AddButton.IsEnabled = n > 0;
    }

    private void Item_Toggled(object sender, RoutedEventArgs e) => UpdateCount();

    private IEnumerable<PickItem> Visible => _view.Cast<PickItem>();

    private void FilterTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        string text = FilterTextBox.Text.Trim();
        _view.Filter = text.Length == 0
            ? null
            : o => o is PickItem p &&
                   (p.Title.Contains(text, StringComparison.OrdinalIgnoreCase) || p.Address.Contains(text, StringComparison.OrdinalIgnoreCase));
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in Visible)
            item.IsChecked = true;
        UpdateCount();
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in Visible)
            item.IsChecked = false;
        UpdateCount();
    }

    private void AddButton_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
