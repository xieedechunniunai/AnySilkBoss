using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Networking;
using AnySilkBoss.Source.Tools;

namespace AnySilkBoss.Source.Handlers;

public static class AudioHandler
{
    private static readonly string[] Names = { "H191-09 SILK A", "H191-14 SILK B" };
    private static readonly Dictionary<string, AudioClip> Tracks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<AudioSource, (AudioClip Original, AudioClip Replacement)> Changed = new();
    private static bool _restoring;

    public static void ApplyPatches(Harmony harmony)
    {
        void Patch(MethodInfo target, string prefix)
        {
            if (target == null) throw new MissingMethodException($"AudioSource hook {prefix}");
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(AudioHandler), prefix));
        }

        Patch(AccessTools.PropertySetter(typeof(AudioSource), nameof(AudioSource.clip)), nameof(Assign));
        Patch(AccessTools.Method(typeof(AudioSource), "PlayHelper", new[] { typeof(AudioSource), typeof(ulong) }), nameof(Play));
        Patch(AccessTools.Method(typeof(AudioSource), "Play", new[] { typeof(double) }), nameof(Scheduled));
        Patch(AccessTools.Method(typeof(AudioSource), "PlayOneShotHelper",
            new[] { typeof(AudioSource), typeof(AudioClip), typeof(float) }), nameof(OneShot));
    }

    // 只读内嵌资源，在 Unity 临时目录中解码，插件目录可以只读、改名或没有 Audio 子目录。
    private static UnityWebRequest Open(string track, out string? path)
    {
        var assembly = typeof(AudioHandler).Assembly;
        path = null;
        string? key = assembly.GetManifestResourceNames().SingleOrDefault(n =>
            n.EndsWith("." + track + ".ogg", StringComparison.OrdinalIgnoreCase));
        if (key == null) throw new FileNotFoundException("编译时未嵌入此曲目");
        using var input = assembly.GetManifestResourceStream(key) ?? throw new FileNotFoundException(key);
        string dir = Path.Combine(Application.temporaryCachePath, "AnySilkBoss");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, Path.GetRandomFileName() + ".ogg");
        using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            path = file;
            input.CopyTo(output);
        }
        var request = UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, AudioType.OGGVORBIS);
        request.timeout = 15;
        return request;
    }

    internal static IEnumerator Preload()
    {
        foreach (string track in Names)
        {
            if (Tracks.TryGetValue(track, out var existing) && existing != null) continue;
            UnityWebRequest? request = null;
            string? path = null;
            try
            {
                UnityWebRequestAsyncOperation operation;
                try
                {
                    request = Open(track, out path);
                    operation = request.SendWebRequest();
                }
                catch (Exception ex)
                {
                    Log.Warn($"[Music] {track} 打开失败，保留原曲: {ex.Message}");
                    continue;
                }

                yield return operation;
                try
                {
                    if (request.result != UnityWebRequest.Result.Success) throw new IOException(request.error);
                    var clip = DownloadHandlerAudioClip.GetContent(request);
                    if (clip == null || clip.samples == 0) throw new InvalidDataException(track);
                    clip.name = "AnySilkBoss " + track;
                    clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
                    Tracks[track] = clip;
                    Log.Info($"[Music] 已加载 {track} {clip.length:F1}s");
                }
                catch (Exception ex) { Log.Warn($"[Music] {track} 解码失败，保留原曲: {ex.Message}"); }
            }
            finally
            {
                request?.Dispose();
                if (path != null)
                {
                    try { File.Delete(path); }
                    catch (Exception e) { Log.Warn($"[Music] 临时文件清理失败: {e.Message}"); }
                }
            }
        }
    }

    private static bool Enabled => !_restoring && Plugin.IsInBossRoom && Tracks.Count > 0;

    private static void Play(AudioSource __0) => Scheduled(__0);
    private static void Scheduled(AudioSource __instance)
    {
        if (!Enabled || __instance == null) return;
        var clip = __instance.clip;
        if (clip != null && Tracks.ContainsKey(clip.name))
            __instance.clip = clip; // 统一由 setter 前缀替换并记录原曲
    }

    private static void Assign(AudioSource __instance, ref AudioClip __0)
    {
        if (!Enabled || __instance == null || __0 == null ||
            !Tracks.TryGetValue(__0.name, out var clip) || clip == null) return;
        Changed[__instance] = (__0, clip);
        Log.Info($"[Music] 播放 {__0.name}");
        __0 = clip;
    }

    private static void OneShot(ref AudioClip __1)
    {
        if (Enabled && __1 != null && Tracks.TryGetValue(__1.name, out var clip) && clip != null)
            __1 = clip;
    }

    internal static void Restore(bool unload = false)
    {
        _restoring = true;
        try
        {
            foreach (var entry in Changed)
            {
                // 跨场景的音源可能已被原版或其他模组接管。仅撤销仍然指向本次替换曲的赋值。
                if (entry.Key == null || entry.Key.clip != entry.Value.Replacement) continue;
                entry.Key.Stop();
                entry.Key.clip = entry.Value.Original;
            }
            Changed.Clear();
            if (unload)
            {
                foreach (var track in Tracks.Values) if (track != null) UnityEngine.Object.Destroy(track);
                Tracks.Clear();
            }
        }
        finally { _restoring = false; }
    }
}
