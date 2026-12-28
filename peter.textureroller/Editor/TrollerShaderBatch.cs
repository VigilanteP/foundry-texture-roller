// TrollerShaderBatch — builds Texture Roller's shader micro-bundle: one
// donor material on the convergence shader, every texture slot filled with
// a dummy so each sampler has a binding at build time. The shader's
// features are multi_compile, so the bundle ships every keyword variant
// and the runtime clones this single donor per library texture.
//
//   Unity -batchmode -projectPath "<FMK>" -executeMethod TrollerShaderBatch.RunAll -quit -logFile <log>

using System;
using System.IO;
using C3.ModKit;
using UnityEditor;
using UnityEngine;

public static class TrollerShaderBatch
{
    const string ModId = "peter.textureroller";
    const string ModFolder = "Assets/" + ModId;
    const string GenFolder = ModFolder + "/Generated";
    const string ModInfoPath = ModFolder + "/" + ModId + "_ModInfo.asset";
    const string SettingsPath = "Assets/ModKitSettings.asset";
    const string DefaultOutput = "/home/peter/projects/foundry/out/troller-staging";

    public static void RunAll()
    {
        try
        {
            if (!Directory.Exists(ModFolder))
                throw new Exception(ModFolder + " missing — symlink broken? run mods/textureroller/setup-links.sh");
            if (!AssetDatabase.IsValidFolder(ModFolder))
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            Generate();
            Build();
            Debug.Log("[TROLLER-BATCH] SUCCESS");
        }
        catch (Exception e)
        {
            Debug.LogError("[TROLLER-BATCH] FAILED: " + e);
            EditorApplication.Exit(1);
        }
    }

    const string ConvShaderPath = ModFolder + "/Shaders/TrollerConvergence.shader";

    static void Generate()
    {
        if (!AssetDatabase.IsValidFolder(GenFolder))
            AssetDatabase.CreateFolder(ModFolder, "Generated");
        var dummy = MakeTex(GenFolder + "/troller_dummy.png", new Color32(255, 255, 255, 255), false);
        var dummyN = MakeTex(GenFolder + "/troller_dummy_n.png", new Color32(128, 128, 255, 255), true);

        var convShader = AssetDatabase.LoadAssetAtPath<Shader>(ConvShaderPath);
        if (convShader == null) throw new Exception(ConvShaderPath + " missing or failed to import");
        var convPath = GenFolder + "/troller_donor_conv.mat";
        var conv = AssetDatabase.LoadAssetAtPath<Material>(convPath);
        if (conv == null)
        {
            conv = new Material(convShader);
            AssetDatabase.CreateAsset(conv, convPath);
        }
        conv.shader = convShader;
        conv.name = "troller_donor_conv";
        conv.mainTexture = dummy;
        conv.SetTexture("_BumpMap", dummyN);
        conv.SetTexture("_MetallicGlossMap", dummy);
        conv.SetTexture("_ParallaxMap", dummy);
        conv.SetTexture("_EmissionMap", dummy);
        conv.SetColor("_EmissionColor", Color.black);
        // Must be on: Unity strips INSTANCING_ON variants from a bundle when
        // no material in it uses instancing, and the runtime cannot tell:
        // enableInstancing on a clone then silently draws one block per call.
        // Bundles before 2026-12-27 had zero instanced variants.
        conv.enableInstancing = true;
        EditorUtility.SetDirty(conv);

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        Debug.Log("[TROLLER-BATCH] convergence donor generated");
    }

    static Texture2D MakeTex(string path, Color32 c, bool normal)
    {
        if (!File.Exists(path))
        {
            var t = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            var px = new Color32[16];
            for (int i = 0; i < 16; i++) px[i] = c;
            t.SetPixels32(px);
            t.Apply();
            File.WriteAllBytes(path, t.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(t);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        }
        if (normal)
        {
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            if (imp != null && imp.textureType != TextureImporterType.NormalMap)
            {
                imp.textureType = TextureImporterType.NormalMap;
                imp.SaveAndReimport();
            }
        }
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    static void Build()
    {
        var settings = AssetDatabase.LoadAssetAtPath<ModKitSettings>(SettingsPath);
        if (settings == null)
        {
            settings = ScriptableObject.CreateInstance<ModKitSettings>();
            AssetDatabase.CreateAsset(settings, SettingsPath);
        }
        var output = Environment.GetEnvironmentVariable("TROLLER_OUTPUT");
        settings.outputFolder = string.IsNullOrEmpty(output) ? DefaultOutput : output;
        settings.compressAssetBundles = false;
        EditorUtility.SetDirty(settings);
        AssetDatabase.SaveAssets();

        var modInfo = AssetDatabase.LoadAssetAtPath<ModInfo>(ModInfoPath);
        if (modInfo == null)
        {
            modInfo = ScriptableObject.CreateInstance<ModInfo>();
            modInfo.identifier = ModId;
            modInfo.displayName = "Texture Roller";
            modInfo.description = "Roll textures onto your builds like paint.";
            AssetDatabase.CreateAsset(modInfo, ModInfoPath);
        }
        Debug.Log("[TROLLER-BATCH] building bundle...");
        if (!ModBuilder.BuildMod(modInfo, settings))
            throw new Exception("ModBuilder.BuildMod returned false");
        Debug.Log("[TROLLER-BATCH] built to " + settings.outputFolder);
    }
}
