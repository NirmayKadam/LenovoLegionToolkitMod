using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LenovoLegionToolkit.WPF.Utils;

namespace LenovoLegionToolkit.WPF.Controls;

/// <summary>
/// The search box in the title bar (Ctrl+K): type a few letters, pick a result with the arrows and Enter (or a click),
/// and the window goes there. Escape closes the list.
/// </summary>
public partial class SearchBoxControl
{
    /// <summary>A result as shown: its title and where it is.</summary>
    public sealed record Result(SearchEntry Entry, string Title, string Where);

    /// <summary>Which places this laptop has (pages can be left out at start). Set by the window.</summary>
    public Func<SearchEntry, bool> IsAvailable { get; set; } = _ => true;

    /// <summary>Says where an entry is, for the second line of a result.</summary>
    public Func<SearchEntry, string> DescribeWhere { get; set; } = e => e.PageTag;

    /// <summary>Raised when a result is chosen.</summary>
    public event EventHandler<SearchEntry>? Chosen;

    public SearchBoxControl() => InitializeComponent();

    /// <summary>Puts the cursor in the box (Ctrl+K).</summary>
    public void FocusBox()
    {
        _textBox.Focus();
        _textBox.SelectAll();
    }

    private void TextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var query = _textBox.Text;
        if (string.IsNullOrWhiteSpace(query))
        {
            _popup.IsOpen = false;
            return;
        }

        var results = SearchIndex.Find(query, IsAvailable).Select(entry => new Result(entry, entry.Title, DescribeWhere(entry))).ToList();
        _results.ItemsSource = results;
        _results.SelectedIndex = results.Count > 0 ? 0 : -1;
        _results.Visibility = results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _noResults.Visibility = results.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        _popup.IsOpen = true;
    }

    private void TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down when _popup.IsOpen && _results.Items.Count > 0:
                _results.SelectedIndex = (_results.SelectedIndex + 1) % _results.Items.Count;
                e.Handled = true;
                break;
            case Key.Up when _popup.IsOpen && _results.Items.Count > 0:
                _results.SelectedIndex = (_results.SelectedIndex - 1 + _results.Items.Count) % _results.Items.Count;
                e.Handled = true;
                break;
            case Key.Enter when _popup.IsOpen:
                Choose(_results.SelectedItem as Result);
                e.Handled = true;
                break;
            case Key.Escape:
                _popup.IsOpen = false;
                _textBox.Clear();
                e.Handled = true;
                break;
        }
    }

    private void Results_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => Choose(_results.SelectedItem as Result);

    private void TextBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // A click in the list moves the focus there; only leaving the search altogether closes it.
        if (e.NewFocus is System.Windows.Media.Visual target && (_popup.Child?.IsAncestorOf(target) ?? false))
            return;
        _popup.IsOpen = false;
    }

    private void Choose(Result? result)
    {
        if (result is null)
            return;

        _popup.IsOpen = false;
        _textBox.Clear();
        Chosen?.Invoke(this, result.Entry);
    }
}
