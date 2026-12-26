using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;

namespace eWeb.UI.Shell;

/// <summary>Writes down what the user types, a moment after they stop.</summary>
public sealed partial class NotesViewModel : ObservableObject, IDisposable
{
    private readonly INoteStore _notes;
    private readonly IDialogs _dialogs;
    private bool _isDirty;
    private int _change;
    private Task _saving = Task.CompletedTask;

    public NotesViewModel(INoteStore notes, IDialogs dialogs)
    {
        (_notes, _dialogs) = (notes, dialogs);
        notes.Changed += OnChanged;
        Items = notes.All;
    }

    internal Func<Task> Pause { get; set; } = () => Task.Delay(600);

    [ObservableProperty] public partial IReadOnlyList<Note> Items { get; private set; }

    /// <summary>The note being written, or null while the list is shown.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsWriting))] public partial long? OpenId { get; private set; }

    [ObservableProperty] public partial string Text { get; set; } = "";

    public bool IsWriting => OpenId is not null;

    public void Dispose()
    {
        _ = SaveAsync();
        _notes.Changed -= OnChanged;
    }

    [RelayCommand]
    public async Task OpenAsync(Note note)
    {
        await SaveAsync();
        OpenId = null;
        Text = note.Text;
        OpenId = note.Id;
    }

    [RelayCommand]
    public async Task AddAsync() => await OpenAsync(await _notes.AddAsync(""));

    [RelayCommand]
    public async Task CloseAsync()
    {
        await SaveAsync();
        // Nobody needs a list of empty notes.
        if (OpenId is { } id && Text.Trim().Length == 0) await _notes.DeleteAsync(id);
        OpenId = null;
    }

    [RelayCommand]
    public async Task DeleteAsync(Note note)
    {
        if (note.Text.Trim().Length > 0 && !_dialogs.Confirm("Delete this note?", note.Title, "Delete", isDangerous: true)) return;
        await _notes.DeleteAsync(note.Id);
    }

    /// <summary>Also waits for what is being written already.</summary>
    internal Task SaveAsync()
    {
        if (!_isDirty || OpenId is not { } id) return _saving;
        _isDirty = false;
        return _saving = WriteAsync(_saving, id, Text);
    }

    private async Task WriteAsync(Task before, long id, string text)
    {
        await before;
        await _notes.UpdateAsync(id, text);
    }

    async partial void OnTextChanged(string value)
    {
        if (OpenId is null) return;
        _isDirty = true;
        var change = ++_change;
        await Pause();
        if (change == _change) await SaveAsync();
    }

    private void OnChanged(object? sender, EventArgs e) => Items = _notes.All;
}