using Avalonia.Controls;
using Avalonia.Interactivity;
using House.ChatDesktop.Services;

namespace House.ChatDesktop.Views;

/// <summary>Project books: what she did on a piece of work, and what she thought while doing it.</summary>
public partial class ProjectBookView : UserControl, IDisposable
{
    private readonly SoulCoreProjectBookClient _client = new();
    private bool _busy;

    public ProjectBookView()
    {
        InitializeComponent();
    }

    public async Task ReloadAsync()
    {
        if (_busy)
            return;
        _busy = true;
        try
        {
            SetStatus("Loading project books…");
            var fetch = await _client.ListBooksAsync().ConfigureAwait(true);
            BookList.ItemsSource = fetch.Books;
            EntryList.ItemsSource = null;
            EntryBody.Text = "";
            if (!string.IsNullOrWhiteSpace(fetch.Problem))
            {
                SetStatus(fetch.Problem);
                return;
            }

            SetStatus(fetch.Books.Count == 0
                ? "No project books yet — they open when she is actually doing the work."
                : $"{fetch.Books.Count} book(s).");
        }
        finally
        {
            _busy = false;
        }
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e) =>
        await ReloadAsync().ConfigureAwait(true);

    private async void BookList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (BookList.SelectedItem is not ProjectBookRow book)
            return;
        await LoadEntriesAsync(book).ConfigureAwait(true);
    }

    private async Task LoadEntriesAsync(ProjectBookRow book)
    {
        if (_busy)
            return;
        _busy = true;
        try
        {
            SetStatus($"Loading {book.Title}…");
            var fetch = await _client.ListEntriesAsync(book.Id).ConfigureAwait(true);
            EntriesHeader.Text = string.IsNullOrWhiteSpace(fetch.BookTitle)
                ? "Entries"
                : $"Entries — {fetch.BookTitle}";
            EntryList.ItemsSource = fetch.Entries;
            EntryBody.Text = "";
            if (!string.IsNullOrWhiteSpace(fetch.Problem))
            {
                SetStatus(fetch.Problem);
                return;
            }

            SetStatus(fetch.Entries.Count == 0
                ? $"No entries in “{book.Title}” yet."
                : $"{fetch.Entries.Count} entry(s) in “{book.Title}”.");
        }
        finally
        {
            _busy = false;
        }
    }

    private void EntryList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (EntryList.SelectedItem is not ProjectEntryRow row)
            return;
        var tools = string.IsNullOrWhiteSpace(row.Tools) ? "" : $"Tools: {row.Tools}\n\n";
        EntryBody.Text = $"{row.When}\n{tools}{row.Body}";
        SetStatus($"Opened entry #{row.Id}.");
    }

    private void SetStatus(string text) => StatusText.Text = text;

    public void Dispose() => _client.Dispose();
}
