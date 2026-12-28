using System;
using System.ComponentModel;
using System.IO;
using System.Linq;

namespace DeskDrawer.Models;

/// One row of a panel's to-do list (see Services.TodoStore). Text and IsDone are persisted in "待办.md";
/// the other properties are view state of the panel.
public sealed class TodoItem : INotifyPropertyChanged
{
    private string _text = "";

    /// The text shown in the row; always a single line (line breaks are not persisted).
    public string Text
    {
        get => _text;
        set
        {
            if (_text == value)
            {
                return;
            }
            _text = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(WorkspaceName)));
        }
    }

    private bool _isDone;

    /// Whether the row is checked off.
    public bool IsDone
    {
        get => _isDone;
        set
        {
            if (_isDone == value)
            {
                return;
            }
            _isDone = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDone)));
        }
    }

    private bool _isHidden;

    /// Set by the panel: the row is collapsed because "hide completed" is on and the item is done.
    public bool IsHidden
    {
        get => _isHidden;
        set
        {
            if (_isHidden == value)
            {
                return;
            }
            _isHidden = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsHidden)));
        }
    }

    private bool _isEditing;

    /// The row shows its in-place editor (the template swaps the text block for the text box).
    public bool IsEditing
    {
        get => _isEditing;
        set
        {
            if (_isEditing == value)
            {
                return;
            }
            _isEditing = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEditing)));
        }
    }

    private string _editText = "";

    /// The text of the in-place editor while the row is being edited.
    public string EditText
    {
        get => _editText;
        set
        {
            if (_editText == value)
            {
                return;
            }
            _editText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EditText)));
        }
    }

    /// The folder name of the row's workspace (a folder of this name inside the panel's directory, kept in sync
    /// by the window); empty when the text has no legal filename character, in which case there is no workspace.
    public string WorkspaceName => WorkspaceFolderName(_text);

    /// Turns to-do text into a Windows folder name: strips the illegal filename characters and trims trailing
    /// dots and spaces; may be empty when nothing legal remains.
    public static string WorkspaceFolderName(string text)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = (text ?? "").Where(c => Array.IndexOf(invalid, c) < 0).ToArray();
        return new string(name).TrimEnd(' ', '.');
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
