using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class UIBundleBuilder
{
    const string BundleName = "trlui";
    const string OutputDirectory = "Bundles";
    const string SourceFolder = "Assets/UI";

    static readonly string[] BundledExtensions = { ".uxml", ".uss", ".svg", ".png", ".jpg", ".ttf" };

    public static void Build()
    {
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

        string[] assetPaths = AssetDatabase
            .FindAssets(string.Empty, new[] { SourceFolder })
            .Select(AssetDatabase.GUIDToAssetPath)
            .Distinct()
            .Where(path => BundledExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
            .ToArray();

        foreach (string path in assetPaths)
        {
            if (AssetImporter.GetAtPath(path) is TextureImporter importer && NeedsConfiguring(importer))
            {
                Configure(importer);
            }
        }

        Directory.CreateDirectory(OutputDirectory);
        AssetBundleBuild build = new AssetBundleBuild { assetBundleName = BundleName, assetNames = assetPaths };
        AssetBundleManifest manifest = BuildPipeline.BuildAssetBundles(
            OutputDirectory,
            new[] { build },
            BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode,
            BuildTarget.StandaloneWindows64
        );

        if (manifest == null)
        {
            throw new Exception("Failed to build the bundle");
        }

        foreach (string path in assetPaths)
        {
            Debug.Log($"BUNDLED {path} as {AssetDatabase.GetMainAssetTypeAtPath(path)?.Name}");
        }
    }

    static bool NeedsConfiguring(TextureImporter importer)
    {
        return importer.mipmapEnabled || importer.npotScale != TextureImporterNPOTScale.None;
    }

    static void Configure(TextureImporter importer)
    {
        importer.mipmapEnabled = false;
        importer.npotScale = TextureImporterNPOTScale.None;
        importer.alphaIsTransparency = true;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.textureCompression = TextureImporterCompression.CompressedHQ;
        importer.maxTextureSize = 4096;
        importer.SaveAndReimport();
    }
}
