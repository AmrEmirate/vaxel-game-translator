// Vaxel Game Translator - BepInEx 5/6 + Harmony Adapter untuk Game Unity
// Kompilasi sebagai Class Library (.NET Framework 4.7.2 / netstandard2.0) dengan referensi BepInEx & UnityEngine.UI / TMPro,
// lalu taruh DLL-nya di <GameDir>\BepInEx\plugins\VaxelUnityPipe.dll

using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using BepInEx;
using HarmonyLib;

namespace VaxelUnityPipe;

[BepInPlugin("id.my.vaxel.gametranslator.unitypipe", "Vaxel Unity Subtitle Pipe", "1.0.0")]
public class VaxelPlugin : BaseUnityPlugin
{
    private static string _lastText = string.Empty;

    private void Awake()
    {
        var harmony = new Harmony("id.my.vaxel.gametranslator.unitypipe");
        harmony.PatchAll();
        Logger.LogInfo("[VaxelUnityPipe] Harmony hooks initialized -> \\\\.\\pipe\\GameTranslatorPipe");
    }

    internal static void SendToPipe(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var sanitized = text.Replace("\r", " ").Replace("\n", " ").Trim();
        if (sanitized == _lastText) return;

        try
        {
            using var client = new NamedPipeClientStream(".", "GameTranslatorPipe", PipeDirection.Out);
            client.Connect(50);
            var bytes = Encoding.UTF8.GetBytes(sanitized + "\n");
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            _lastText = sanitized;
        }
        catch
        {
            // Abaikan jika launcher belum dibuka
        }
    }
}

// Contoh patch untuk TextMeshPro (TMPro.TMP_Text.set_text)
[HarmonyPatch("TMPro.TMP_Text", "set_text")]
internal static class TmpTextPatch
{
    private static void Postfix(object __instance, string value)
    {
        // Filter opsional berdasarkan nama GameObject subtitle/dialog
        VaxelPlugin.SendToPipe(value);
    }
}
