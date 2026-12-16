using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using UnityEngine;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using AnySilkBoss.Source.Tools;

namespace AnySilkBoss.Source.Behaviours.Normal
{
    /// <summary>
    /// 挂载到 Rubble Field 生成的石头上，修改其 Control FSM 中 Drop 状态的 AccelerateToY 的 targetSpeed
    /// 支持 Mid 和 Large 两种石头，每种有不同的 Sprite 子物品
    /// </summary>
    internal class RubbleRockBehavior : MonoBehaviour
    {
        public float TargetSpeed = -19f;

        private static readonly Dictionary<Sprite, Sprite> Replacements = new();
        private static readonly HashSet<string> Unsupported = new();
        private static readonly HashSet<RubbleRockBehavior> Active = new();
        private readonly List<(SpriteRenderer renderer, Sprite original, Sprite replacement, Color color)> _sprites = new();

        private void OnEnable()
        {
            if (!Plugin.IsInBossRoom) return;
            ModifyDropState();
            var sprites = transform.Find("boulder/Sprites");
            if (sprites == null) return;
            foreach (Transform child in sprites)
            {
                var renderer = child.GetComponent<SpriteRenderer>();
                if (renderer == null || renderer.sprite == null) continue;
                Sprite original = renderer.sprite;
                if (!original.name.StartsWith("Silk_Boulders_", StringComparison.Ordinal)) continue;
                var replacement = GetReplacement(original);
                if (replacement == null) continue;
                Active.Add(this);
                _sprites.Add((renderer, original, replacement, renderer.color));
                renderer.sprite = replacement;
                if (gameObject.name.Contains("Large")) renderer.color = Color.white;
            }
        }

        private void OnDisable()
        {
            foreach (var pair in _sprites)
            {
                if (pair.renderer == null || pair.renderer.sprite != pair.replacement) continue;
                pair.renderer.sprite = pair.original;
                if (gameObject.name.Contains("Large")) pair.renderer.color = pair.color;
            }
            _sprites.Clear();
            Active.Remove(this);
        }

        internal static void ReleaseTextures()
        {
            foreach (var rock in Active.ToArray())
                if (rock != null) rock.OnDisable();
            Active.Clear();
            foreach (var sprite in Replacements.Values)
            {
                if (sprite == null) continue;
                var texture = sprite.texture;
                Destroy(sprite);
                if (texture != null) Destroy(texture);
            }
            Replacements.Clear();
            Unsupported.Clear();
        }

        private static Sprite? GetReplacement(Sprite original)
        {
            if (Replacements.TryGetValue(original, out var cached) && cached != null) return cached;
            if (Unsupported.Contains(original.name)) return null;
            Texture2D? texture = null;
            Sprite? replacement = null;
            try
            {
                var assembly = typeof(RubbleRockBehavior).Assembly;
                string suffix = ".Rocks." + original.name + ".bytes";
                string key = assembly.GetManifestResourceNames().Single(n => n.EndsWith(suffix, StringComparison.Ordinal));
                using var stream = assembly.GetManifestResourceStream(key) ?? throw new FileNotFoundException(key);
                using var reader = new BinaryReader(stream);
                int width = reader.ReadInt32(), height = reader.ReadInt32();
                if (width <= 0 || height <= 0 || width > 1024 || height > 1024 ||
                    original.rect.width != width || original.rect.height != height)
                    throw new InvalidDataException($"精灵尺寸已变更 {original.rect.size}");

                using var deflate = new GZipStream(stream, CompressionMode.Decompress);
                using var pixels = new BinaryReader(deflate);
                var rgba = pixels.ReadBytes(width * height * 4);
                if (rgba.Length != width * height * 4) throw new EndOfStreamException(key);
                texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
                {
                    filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
                    name = "AnySilkBoss " + original.name
                };
                texture.LoadRawTextureData(rgba);
                texture.Apply(false, true);
                var pivot = original.pivot;
                replacement = Sprite.Create(texture, new Rect(0, 0, width, height),
                    new Vector2(pivot.x / width, pivot.y / height), original.pixelsPerUnit,
                    0, SpriteMeshType.FullRect, original.border);
                replacement.name = original.name;
                // 原图集使用紧密打包。复制多边形，避免采到矩形角落内的其他精灵。
                var vertices = original.vertices;
                for (int i = 0; i < vertices.Length; i++)
                {
                    var pixel = vertices[i] * original.pixelsPerUnit + pivot;
                    vertices[i] = new Vector2(Mathf.Clamp(pixel.x, 0, width), Mathf.Clamp(pixel.y, 0, height));
                }
                replacement.OverrideGeometry(vertices, original.triangles);
                Replacements[original] = replacement;
                Log.Info($"[Rock] {original.name} {width}x{height} vertices={vertices.Length}");
                return replacement;
            }
            catch (Exception ex)
            {
                if (replacement != null) Destroy(replacement);
                if (texture != null) Destroy(texture);
                Unsupported.Add(original.name);
                Log.Warn($"[Rock] {original.name} 保留原图: {ex.Message}");
                return null;
            }
        }

        private void ModifyDropState()
        {
            // 查找名为 "Control" 的 PlayMakerFSM
            var controlFsm = GetComponents<PlayMakerFSM>()
                .FirstOrDefault(fsm => fsm.FsmName == "Control");

            if (controlFsm == null) return;

            // 查找 "Drop" 状态
            var dropState = controlFsm.FsmStates.FirstOrDefault(s => s.Name == "Drop");
            if (dropState == null) return;

            // 查找第一个 AccelerateToY 行为并修改 targetSpeed
            var accelerateAction = dropState.Actions.OfType<AccelerateToY>().FirstOrDefault();
            if (accelerateAction != null)
            {
                accelerateAction.targetSpeed = TargetSpeed;
            }
        }

    }
}
