using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XivToolsUI.Services;

namespace XivToolsUI.ViewModels;

public partial class MeshChoice : ObservableObject
{
    public MeshInfo Info { get; }
    [ObservableProperty] private bool _isSelected;

    public MeshChoice(MeshInfo info) { Info = info; }

    public string Summary =>
        $"#{Info.Index}   {Info.Material}   |   {Info.Verts:N0} verts, {Info.Parts} part(s)   |   height {Info.YMin:F2} to {Info.YMax:F2}";
}

public partial class MergeModelsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private int _meshRequest;

    public ModPickerViewModel Primary { get; }
    public ModPickerViewModel MergeIn { get; }
    public ObservableCollection<MeshChoice> Meshes { get; } = new();

    [ObservableProperty] private string _outputName = "";
    [ObservableProperty] private bool   _copyTextures = true;
    [ObservableProperty] private bool   _exportPmp;
    [ObservableProperty] private string _statusMsg = "Merge meshes from one mod's model into another mod's model";
    [ObservableProperty] private string _hint = "";
    [ObservableProperty] private bool   _isBusy;
    [ObservableProperty] private bool   _canMerge;

    private string OutputPath => Path.Combine(_main.Settings.ModsPath, OutputName.Trim());

    public MergeModelsViewModel(MainViewModel main)
    {
        _main = main;
        Primary = new ModPickerViewModel("primary mod", () => main.Settings.ModsPath);
        MergeIn = new ModPickerViewModel("mod to merge from", () => main.Settings.ModsPath);
        Primary.Changed += OnPickerChanged;
        MergeIn.Changed += () => { OnPickerChanged(); _ = RefreshMeshesAsync(); };
        main.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.IsInitialized)) UpdateState(); };
        UpdateState();
    }

    partial void OnOutputNameChanged(string value) => UpdateState();
    partial void OnIsBusyChanged(bool value) => UpdateState();

    private void OnPickerChanged()
    {
        if (OutputName.Length == 0 && Primary.Source != null && MergeIn.Source != null)
            OutputName = Sanitize($"{Primary.Source.Name} + {MergeIn.Source.Name}");
        UpdateState();
    }

    private static string Sanitize(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();

    private async Task RefreshMeshesAsync()
    {
        var request = ++_meshRequest;
        var keep = Meshes.Where(m => m.IsSelected).Select(m => m.Info.Index).ToHashSet();
        var file = MergeIn.ResolvedModelFile;
        var game = MergeIn.SelectedModel?.GamePath;
        Meshes.Clear();
        if (file != null && game != null && FrameworkService.Instance.IsInitialized) {
            try {
                var list = await Task.Run(() => ModelMergeService.ListMeshesAsync(file, game));
                if (request != _meshRequest) return;
                foreach (var info in list) {
                    var mesh = new MeshChoice(info) { IsSelected = keep.Contains(info.Index) };
                    mesh.PropertyChanged += (_, _) => UpdateState();
                    Meshes.Add(mesh);
                }
            } catch (Exception ex) {
                StatusMsg = $"Could not read model: {ex.Message}";
            }
        }
        UpdateState();
    }

    private void UpdateState()
    {
        string? problem = null;
        var name = OutputName.Trim();
        if (!FrameworkService.Instance.IsInitialized) problem = "Game cache not initialized, check Settings";
        else if (Primary.ResolvedModelFile == null) problem = "Pick the primary mod and its model";
        else if (MergeIn.ResolvedModelFile == null) problem = "Pick the mod to merge from and its model";
        else if (string.Equals(Primary.SelectedModel!.GamePath, MergeIn.SelectedModel!.GamePath, StringComparison.OrdinalIgnoreCase))
            problem = "Both models use the same game path, so the merge-from model would be overwritten by the primary one";
        else if (!Meshes.Any(m => m.IsSelected)) problem = "Select at least one mesh to merge in";
        else if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            problem = "Enter a valid name for the merged mod";
        else if (Directory.Exists(OutputPath)) problem = "A mod with that name already exists";

        Hint = problem ?? "";
        CanMerge = problem == null && !IsBusy;
    }

    [RelayCommand]
    private async Task MergeAsync()
    {
        if (!CanMerge) return;
        var request = new MergeRequest(
            Primary.Source!, Primary.SelectedModel!.GamePath,
            MergeIn.Source!, MergeIn.SelectedModel!.GamePath,
            Meshes.Where(m => m.IsSelected).Select(m => m.Info.Index).ToList(),
            CopyTextures, OutputPath, ExportPmp);

        IsBusy = true;
        StatusMsg = $"Merging into {OutputName.Trim()}...";
        _main.SetStatus(StatusMsg);
        try {
            await Task.Run(() => ModelMergeService.MergeAsync(request));
            StatusMsg = $"Created {OutputName.Trim()}. Reload the mod list in Penumbra to see it.";
            ToastService.Instance.Success(StatusMsg);
            await _main.ModList.LoadModsAsync();
            Primary.RefreshInstalled();
            MergeIn.RefreshInstalled();
        } catch (Exception ex) {
            StatusMsg = $"Merge error: {ex.Message}";
            ToastService.Instance.Error(StatusMsg);
        }
        _main.SetStatus(StatusMsg);
        IsBusy = false;
    }
}
