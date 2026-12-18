using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BRPLAYER.Helpers;

namespace BRPLAYER.Controls;

public partial class NoteEditorDialog : Window
{
    private readonly bool _isModal;

    public string NoteText { get; private set; } = string.Empty;
    public bool DeleteRequested { get; private set; }

    public event Action<string>? NoteSaved;
    public event Action? NoteDeleteRequested;
    public event Action? PlayRequested;

    public NoteEditorDialog(
        double timestampSeconds,
        string? existingText = null,
        bool isEditMode = false,
        bool isModal = true,
        string? contextLabel = null)
    {
        InitializeComponent();
        _isModal = isModal;

        TimestampBadgeText.Text = TimeFormatter.FormatDuration(timestampSeconds);
        HeaderTitleText.Text = isEditMode
            ? (string.IsNullOrWhiteSpace(contextLabel) ? "Note" : contextLabel)
            : "Add Video Note";
        HeaderSubtitleText.Text = isEditMode
            ? "Playing continues · Click Play to jump here"
            : "Video paused while writing · Ctrl+Enter to save";

        if (!string.IsNullOrEmpty(existingText))
        {
            NoteTextBox.Text = existingText;
            UpdateTextDirection(existingText);
        }

        if (isEditMode)
        {
            DeleteButton.Visibility = Visibility.Visible;
            PlayNoteButton.Visibility = Visibility.Visible;
        }

        Loaded += (_, _) =>
        {
            NoteTextBox.Focus();
            NoteTextBox.CaretIndex = NoteTextBox.Text.Length;
        };
    }

    private void NoteTextBox_TextChanged(object sender, TextChangedEventArgs e) =>
        UpdateTextDirection(NoteTextBox.Text);

    private void UpdateTextDirection(string? text)
    {
        bool isRtl = false;
        if (!string.IsNullOrEmpty(text))
        {
            foreach (char ch in text)
            {
                if (ch is >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F' or >= '\uFB50' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF')
                {
                    isRtl = true;
                    break;
                }
            }
        }
        NoteTextBox.FlowDirection = isRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void PlayNote_Click(object sender, RoutedEventArgs e) =>
        PlayRequested?.Invoke();

    private void Save_Click(object sender, RoutedEventArgs e) => CommitSave();

    private void CommitSave()
    {
        string trimmed = (NoteTextBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            NoteTextBox.Focus();
            return;
        }

        NoteText = trimmed;
        NoteSaved?.Invoke(trimmed);

        if (_isModal) DialogResult = true;
        else Close();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        DeleteRequested = true;
        NoteDeleteRequested?.Invoke();

        if (_isModal) DialogResult = true;
        else Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_isModal) DialogResult = false;
        else Close();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Cancel_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            CommitSave();
            e.Handled = true;
        }
    }
}
