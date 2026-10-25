using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XivToolsUI.Services;

namespace XivToolsUI.ViewModels;

public partial class OptionChoice : ObservableObject
{
    public string Name { get; }
    public int Index { get; }
    [ObservableProperty] private bool _isChecked;

    public OptionChoice(string name, int index) { Name = name; Index = index; }
    public override string ToString() => Name;
}

public partial class GroupChoice : ObservableObject
{
    private readonly ModGroup _group;
    private readonly Action _changed;
    private bool _syncing;

    public string Name => _group.Name;
    public bool IsMulti => _group.IsMulti;
    public ObservableCollection<OptionChoice> Options { get; } = new();
    [ObservableProperty] private OptionChoice? _selected;

    public GroupChoice(ModGroup group, Action changed)
    {
        _group = group;
        _changed = changed;
        for (var i = 0; i < group.Options.Count; i++) {
            var option = new OptionChoice(group.Options[i].Name, i) { IsChecked = group.Selected.Contains(i) };
            option.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(OptionChoice.IsChecked)) OnChecked(option); };
            Options.Add(option);
        }
        if (!group.IsMulti) _selected = Options.FirstOrDefault(o => group.Selected.Contains(o.Index));
    }

    partial void OnSelectedChanged(OptionChoice? value)
    {
        if (_syncing || IsMulti) return;
        _group.Selected.Clear();
        if (value != null) _group.Selected.Add(value.Index);
        _changed();
    }

    private void OnChecked(OptionChoice option)
    {
        if (_syncing || !IsMulti) return;
        if (option.IsChecked) _group.Selected.Add(option.Index); else _group.Selected.Remove(option.Index);
        _changed();
    }

    public void Choose(int index)
    {
        _syncing = true;
        if (IsMulti) {
            _group.Selected.Add(index);
            Options[index].IsChecked = true;
        } else {
            _group.Selected.Clear();
            _group.Selected.Add(index);
            Selected = Options[index];
        }
        _syncing = false;
    }
}

public record ModelEntry(string GamePath, string Display)
{
    public override string ToString() => Display;
}

public partial class ModPickerViewModel : ObservableObject
{
    private readonly Func<string> _modsPath;
    private bool _loading;

    public event Action? Changed;

    public string Title { get; }
    public ModSource? Source { get; private set; }
    public ObservableCollection<string> InstalledMods { get; } = new();
    public ObservableCollection<ModelEntry> Models { get; } = new();
    public ObservableCollection<GroupChoice> Groups { get; } = new();

    [ObservableProperty] private string? _selectedInstalled;
    [ObservableProperty] private ModelEntry? _selectedModel;
    [ObservableProperty] private string _label = "No mod loaded";
    [ObservableProperty] private string _note = "";
    [ObservableProperty] private bool _hasGroups;

    public string? ResolvedModelFile =>
        SelectedModel == null ? null : Source?.ResolveFiles().GetValueOrDefault(SelectedModel.GamePath);

    public ModPickerViewModel(string title, Func<string> modsPath)
    {
        Title = title;
        _modsPath = modsPath;
        RefreshInstalled();
    }

    public void RefreshInstalled()
    {
        InstalledMods.Clear();
        var dir = _modsPath();
        if (!Directory.Exists(dir)) return;
        foreach (var d in Directory.GetDirectories(dir).OrderBy(Path.GetFileName))
            InstalledMods.Add(Path.GetFileName(d)!);
    }

    partial void OnSelectedInstalledChanged(string? value)
    {
        if (value != null && !_loading) LoadPath(Path.Combine(_modsPath(), value));
    }

    partial void OnSelectedModelChanged(ModelEntry? value)
    {
        if (value != null && Source != null && !Source.ResolveFiles().ContainsKey(value.GamePath)
            && Source.FindProvider(value.GamePath) is { } p)
            Groups[Source.Groups.IndexOf(p.Group)].Choose(p.Option);
        Changed?.Invoke();
    }

    [RelayCommand]
    private async Task BrowsePmpAsync()
    {
        var files = await GetTopLevel()?.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
            Title = $"Select {Title}",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Penumbra modpack") { Patterns = new[] { "*.pmp" } } }
        }) ?? Array.Empty<IStorageFile>();
        if (files.Count == 0) return;

        _loading = true;
        SelectedInstalled = null;
        _loading = false;
        LoadPath(files[0].Path.LocalPath);
    }

    private void LoadPath(string path)
    {
        Source?.Dispose();
        Source = null;
        Groups.Clear();
        Models.Clear();
        SelectedModel = null;
        HasGroups = false;
        Note = "";
        try {
            var src = ModSource.Load(path);
            Source = src;
            foreach (var g in src.Groups) Groups.Add(new GroupChoice(g, () => Changed?.Invoke()));
            foreach (var m in src.ModelPaths())
                Models.Add(new ModelEntry(m, src.FindProvider(m) is { } p ? $"{m}   [{p.Group.Name} / {p.Group.Options[p.Option].Name}]" : m));
            HasGroups = Groups.Count > 0;
            Label = src.Author.Length > 0 ? $"{src.Name} by {src.Author}" : src.Name;
            if (src.IgnoredGroups > 0) Note = $"{src.IgnoredGroups} unsupported option group(s) ignored";
            if (Models.Count == 0) Note = "This mod has no models";
        } catch (Exception ex) {
            Label = "Failed to load";
            Note = ex.Message;
        }
        Changed?.Invoke();
    }

    private Avalonia.Controls.TopLevel? GetTopLevel() =>
        Avalonia.Application.Current?.ApplicationLifetime is
            Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d
            ? Avalonia.Controls.TopLevel.GetTopLevel(d.MainWindow) : null;
}
