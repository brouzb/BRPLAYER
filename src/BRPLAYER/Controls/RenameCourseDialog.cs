using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace BRPLAYER.Controls;

/// <summary>
/// Clean dark Apple-styled dialog for renaming a course inside BRPLAYER (never modifies folder names on disk).
/// </summary>
public sealed class RenameCourseDialog : Window
{
    private readonly TextBox _nameBox;

    public string NewCourseName => _nameBox.Text.Trim();

    public RenameCourseDialog(
        string currentName,
        string? dialogTitle = null,
        string? subtitle = null,
        string? confirmButtonText = null)
    {
        string resolvedTitle = string.IsNullOrWhiteSpace(dialogTitle) ? "Rename Course" : dialogTitle.Trim();
        string resolvedSubtitle = string.IsNullOrWhiteSpace(subtitle)
            ? "Changes the display name inside BRPLAYER only (your folder on disk stays untouched)."
            : subtitle.Trim();
        string resolvedConfirm = string.IsNullOrWhiteSpace(confirmButtonText) ? "Save Name" : confirmButtonText.Trim();

        Title = resolvedTitle;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        AllowsTransparency = false;
        Background = (Brush)Application.Current.FindResource("BgPanelBrush");
        Foreground = (Brush)Application.Current.FindResource("TextPrimaryBrush");
        FontFamily = (FontFamily)Application.Current.FindResource("AppFont");

        var rootBorder = new Border
        {
            BorderBrush = (Brush)Application.Current.FindResource("BorderStrongBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20, 16, 20, 18)
        };

        var stack = new StackPanel();

        // Draggable Header
        var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 12), Background = Brushes.Transparent };
        headerGrid.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); };

        var titleStack = new StackPanel();
        titleStack.Children.Add(new TextBlock
        {
            Text = resolvedTitle,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = resolvedSubtitle,
            FontSize = 11,
            Foreground = (Brush)Application.Current.FindResource("TextSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0)
        });
        headerGrid.Children.Add(titleStack);
        stack.Children.Add(headerGrid);

        // Input Box
        var inputBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(20, 20, 24)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(64, 156, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 16)
        };

        _nameBox = new TextBox
        {
            Text = currentName ?? string.Empty,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = (Brush)Application.Current.FindResource("TextPrimaryBrush"),
            CaretBrush = new SolidColorBrush(Color.FromRgb(100, 210, 255)),
            FontSize = 13,
            FontFamily = FontFamily,
            MaxLength = 140
        };
        inputBorder.Child = _nameBox;
        stack.Children.Add(inputBorder);

        // Action Buttons
        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var cancelBtn = new Button
        {
            Content = "Cancel",
            Style = (Style)Application.Current.FindResource("SecondaryButtonStyle"),
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true
        };
        cancelBtn.Click += (_, _) => { DialogResult = false; Close(); };

        var saveBtn = new Button
        {
            Content = resolvedConfirm,
            Style = (Style)Application.Current.FindResource("PrimaryButtonStyle"),
            Padding = new Thickness(16, 6, 16, 6),
            IsDefault = true
        };
        saveBtn.Click += (_, _) => CommitIfValid();

        btnPanel.Children.Add(cancelBtn);
        btnPanel.Children.Add(saveBtn);
        stack.Children.Add(btnPanel);

        rootBorder.Child = stack;
        Content = rootBorder;

        ContentRendered += (_, _) =>
        {
            Activate();
            _nameBox.Focus();
            Keyboard.Focus(_nameBox);
            _nameBox.SelectAll();
        };
    }

    private void CommitIfValid()
    {
        if (string.IsNullOrWhiteSpace(_nameBox.Text))
        {
            _nameBox.Focus();
            return;
        }
        DialogResult = true;
        Close();
    }
}
