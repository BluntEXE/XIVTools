using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using xivModdingFramework.Models.DataContainers;
using xivModdingFramework.Models.FileTypes;
using xivModdingFramework.Mods;
using xivModdingFramework.SqPack.FileTypes;

namespace XivToolsUI.Services;

public record MeshInfo(int Index, string Material, int Parts, int Verts, float YMin, float YMax);

public record MergeRequest(ModSource Primary, string PrimaryModel, ModSource MergeIn, string MergeInModel,
    IReadOnlyList<int> Meshes, bool CopyTextures, string OutputDir, bool ExportPmp);

public static class ModelMergeService
{
    private const int MaterialSet = 1;

    public static async Task<List<MeshInfo>> ListMeshesAsync(string mdlFile, string gamePath)
    {
        var tt = await TTModel.FromRaw(Mdl.GetXivMdl(await File.ReadAllBytesAsync(mdlFile), gamePath));
        return tt.MeshGroups.Select((g, i) => {
            var v = g.Parts.SelectMany(p => p.Vertices).ToList();
            return new MeshInfo(i, Path.GetFileName(g.Material ?? ""), g.Parts.Count, v.Count,
                v.Count == 0 ? 0 : v.Min(x => x.Position.Y), v.Count == 0 ? 0 : v.Max(x => x.Position.Y));
        }).ToList();
    }

    public static async Task MergeAsync(MergeRequest r)
    {
        var settings = new ModTransactionSettings {
            StorageType = EFileStorageType.UncompressedIndividual,
            Target = ETransactionTarget.PenumbraModFolder,
            TargetPath = r.OutputDir,
        };
        var tx = await ModTransaction.BeginTransaction(true, null, settings, true);
        try {
            await StageAsync(r.MergeIn, tx);
            tx.Start();
            await StageAsync(r.Primary, tx);
            foreach (var mesh in r.Meshes)
                await Mdl.MergeModels(r.PrimaryModel, r.MergeInModel, MaterialSet, mesh, r.CopyTextures, "XIVTools", tx);
            await ModTransaction.CommitTransaction(tx);
        } catch {
            await ModTransaction.CancelTransaction(tx, true);
            TryDelete(r.OutputDir);
            throw;
        }
        WriteMeta(r);
        if (r.ExportPmp) ZipFile.CreateFromDirectory(r.OutputDir, r.OutputDir.TrimEnd('/') + ".pmp");
    }

    private static async Task StageAsync(ModSource src, ModTransaction tx)
    {
        foreach (var (game, file) in src.ResolveFiles())
            await Dat.WriteModFile(await File.ReadAllBytesAsync(file), game, "XIVTools", null, tx, false);
    }

    private static void WriteMeta(MergeRequest r)
    {
        var path = Path.Combine(r.OutputDir, "meta.json");
        var meta = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        meta["Author"] = string.Join(", ", new[] { r.Primary.Author, r.MergeIn.Author }.Where(a => a.Length > 0).Distinct());
        meta["Description"] = $"Merged with XIVTools from \"{r.Primary.Name}\" and \"{r.MergeIn.Name}\". Please support the original creators.";
        File.WriteAllText(path, meta.ToJsonString(new JsonSerializerOptions {
            WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }
}
