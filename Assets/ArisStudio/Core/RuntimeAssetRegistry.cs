using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ArisStudio.Core
{
    /// <summary>
    /// Composite ownership handle for runtime-instantiated Spine 4.2 assets
    /// (Root GameObject, SkeletonDataAsset, SpineAtlasAsset, TextAsset, Materials, Textures).
    /// Disposing destroys the GameObject (even when inactive) and releases all native GPU/memory objects.
    /// </summary>
    public sealed class SpineAssetHandle : IDisposable
    {
        public GameObject RootObject;
        public ScriptableObject SkeletonDataAsset;
        public ScriptableObject AtlasAsset;
        public TextAsset SkelTextAsset;
        public readonly List<Material> Materials = new List<Material>();
        public readonly List<Texture2D> Textures = new List<Texture2D>();
        private bool disposed;

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            RuntimeAssetRegistry.DestroyUnityObject(RootObject);
            RootObject = null;

            RuntimeAssetRegistry.DestroyUnityObject(SkeletonDataAsset);
            SkeletonDataAsset = null;

            RuntimeAssetRegistry.DestroyUnityObject(AtlasAsset);
            AtlasAsset = null;

            RuntimeAssetRegistry.DestroyUnityObject(SkelTextAsset);
            SkelTextAsset = null;

            for (var i = 0; i < Materials.Count; i++)
            {
                RuntimeAssetRegistry.DestroyUnityObject(Materials[i]);
            }
            Materials.Clear();

            for (var i = 0; i < Textures.Count; i++)
            {
                RuntimeAssetRegistry.DestroyUnityObject(Textures[i]);
            }
            Textures.Clear();
        }
    }

    /// <summary>
    /// Composite ownership handle for multi-sprite static character assets (load char / charC).
    /// </summary>
    public sealed class SpriteSetHandle : IDisposable
    {
        public GameObject RootObject;
        public readonly List<Material> Materials = new List<Material>();
        public readonly List<Sprite> Sprites = new List<Sprite>();
        public readonly List<Texture2D> Textures = new List<Texture2D>();
        private bool disposed;

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            RuntimeAssetRegistry.DestroyUnityObject(RootObject);
            RootObject = null;

            for (var i = 0; i < Materials.Count; i++)
            {
                RuntimeAssetRegistry.DestroyUnityObject(Materials[i]);
            }
            Materials.Clear();

            for (var i = 0; i < Sprites.Count; i++)
            {
                RuntimeAssetRegistry.DestroyUnityObject(Sprites[i]);
            }
            Sprites.Clear();

            for (var i = 0; i < Textures.Count; i++)
            {
                RuntimeAssetRegistry.DestroyUnityObject(Textures[i]);
            }
            Textures.Clear();
        }
    }

    /// <summary>
    /// Centralized lifecycle, session-versioning, and optional LRU eviction registry for dynamically created
    /// Unity native assets (Texture2D, AudioClip, Material, Mesh, Font, Sprite, Spine runtime bundles).
    /// </summary>
    public sealed class RuntimeAssetRegistry
    {
        public static RuntimeAssetRegistry Shared { get; } = new RuntimeAssetRegistry();

        private sealed class ScopeBucket
        {
            public int Version = 1;
            public readonly Dictionary<string, Object> KeyedObjects =
                new Dictionary<string, Object>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, IDisposable> KeyedHandles =
                new Dictionary<string, IDisposable>(StringComparer.OrdinalIgnoreCase);
            public readonly LinkedList<string> LruOrder = new LinkedList<string>();
            public readonly Dictionary<string, LinkedListNode<string>> LruNodes =
                new Dictionary<string, LinkedListNode<string>>(StringComparer.OrdinalIgnoreCase);
            public readonly List<Object> TransientObjects = new List<Object>();
        }

        private readonly Dictionary<string, ScopeBucket> scopes =
            new Dictionary<string, ScopeBucket>(StringComparer.OrdinalIgnoreCase);

        public int GetScopeVersion(string scope)
        {
            return GetOrCreateScope(scope).Version;
        }

        public bool IsScopeVersionCurrent(string scope, int capturedVersion)
        {
            return GetOrCreateScope(scope).Version == capturedVersion;
        }

        public int BumpScopeVersion(string scope)
        {
            var bucket = GetOrCreateScope(scope);
            unchecked
            {
                bucket.Version++;
                if (bucket.Version <= 0)
                {
                    bucket.Version = 1;
                }
            }
            return bucket.Version;
        }

        public void RegisterOrReplaceObject(string scope, string key, Object asset, int maxEntries = 0)
        {
            if (string.IsNullOrEmpty(scope) || string.IsNullOrEmpty(key))
            {
                return;
            }

            var bucket = GetOrCreateScope(scope);
            if (bucket.KeyedObjects.TryGetValue(key, out var existing) && !ReferenceEquals(existing, asset))
            {
                DestroyUnityObject(existing);
            }

            if (ReferenceEquals(asset, null))
            {
                bucket.KeyedObjects.Remove(key);
                RemoveLruKey(bucket, key);
                return;
            }

            bucket.KeyedObjects[key] = asset;
            TouchLruKey(bucket, key);
            EnforceObjectLruLimit(bucket, maxEntries, key);
        }

        public void RegisterOrReplaceHandle(string scope, string key, IDisposable handle, int maxEntries = 0)
        {
            if (string.IsNullOrEmpty(scope) || string.IsNullOrEmpty(key))
            {
                return;
            }

            var bucket = GetOrCreateScope(scope);
            if (bucket.KeyedHandles.TryGetValue(key, out var existing) && !ReferenceEquals(existing, handle))
            {
                existing?.Dispose();
            }

            if (handle == null)
            {
                bucket.KeyedHandles.Remove(key);
                RemoveLruKey(bucket, key);
                return;
            }

            bucket.KeyedHandles[key] = handle;
            TouchLruKey(bucket, key);
            EnforceHandleLruLimit(bucket, maxEntries, key);
        }

        public void RegisterTransientObject(string scope, Object asset)
        {
            if (string.IsNullOrEmpty(scope) || ReferenceEquals(asset, null))
            {
                return;
            }

            GetOrCreateScope(scope).TransientObjects.Add(asset);
        }

        public void TouchKey(string scope, string key)
        {
            if (string.IsNullOrEmpty(scope) || string.IsNullOrEmpty(key))
            {
                return;
            }

            if (scopes.TryGetValue(scope, out var bucket) &&
                (bucket.KeyedObjects.ContainsKey(key) || bucket.KeyedHandles.ContainsKey(key)))
            {
                TouchLruKey(bucket, key);
            }
        }

        public void ReleaseKey(string scope, string key)
        {
            if (string.IsNullOrEmpty(scope) || string.IsNullOrEmpty(key))
            {
                return;
            }

            if (!scopes.TryGetValue(scope, out var bucket))
            {
                return;
            }

            if (bucket.KeyedObjects.TryGetValue(key, out var obj))
            {
                bucket.KeyedObjects.Remove(key);
                DestroyUnityObject(obj);
            }

            if (bucket.KeyedHandles.TryGetValue(key, out var handle))
            {
                bucket.KeyedHandles.Remove(key);
                handle?.Dispose();
            }

            RemoveLruKey(bucket, key);
        }

        public int ClearScope(string scope)
        {
            var bucket = GetOrCreateScope(scope);
            var nextVersion = BumpScopeVersion(scope);

            foreach (var kv in bucket.KeyedHandles)
            {
                kv.Value?.Dispose();
            }
            bucket.KeyedHandles.Clear();

            foreach (var kv in bucket.KeyedObjects)
            {
                DestroyUnityObject(kv.Value);
            }
            bucket.KeyedObjects.Clear();

            for (var i = 0; i < bucket.TransientObjects.Count; i++)
            {
                DestroyUnityObject(bucket.TransientObjects[i]);
            }
            bucket.TransientObjects.Clear();

            bucket.LruNodes.Clear();
            bucket.LruOrder.Clear();
            return nextVersion;
        }

        public void ClearAll()
        {
            var keys = new List<string>(scopes.Keys);
            for (var i = 0; i < keys.Count; i++)
            {
                ClearScope(keys[i]);
            }
        }

        public static void DestroyUnityObject(Object obj)
        {
            if (ReferenceEquals(obj, null) || obj == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                Object.Destroy(obj);
            }
            else
            {
                Object.DestroyImmediate(obj);
            }
        }

        private ScopeBucket GetOrCreateScope(string scope)
        {
            var normalized = string.IsNullOrEmpty(scope) ? "Default" : scope;
            if (!scopes.TryGetValue(normalized, out var bucket))
            {
                bucket = new ScopeBucket();
                scopes[normalized] = bucket;
            }

            return bucket;
        }

        private static void TouchLruKey(ScopeBucket bucket, string key)
        {
            if (bucket.LruNodes.TryGetValue(key, out var existingNode))
            {
                bucket.LruOrder.Remove(existingNode);
                bucket.LruOrder.AddLast(existingNode);
                return;
            }

            var node = bucket.LruOrder.AddLast(key);
            bucket.LruNodes[key] = node;
        }

        private static void RemoveLruKey(ScopeBucket bucket, string key)
        {
            if (bucket.LruNodes.TryGetValue(key, out var node))
            {
                bucket.LruOrder.Remove(node);
                bucket.LruNodes.Remove(key);
            }
        }

        private static void EnforceObjectLruLimit(ScopeBucket bucket, int maxEntries, string protectedKey)
        {
            if (maxEntries <= 0)
            {
                return;
            }

            while (bucket.KeyedObjects.Count > maxEntries && bucket.LruOrder.First != null)
            {
                var candidate = bucket.LruOrder.First.Value;
                if (string.Equals(candidate, protectedKey, StringComparison.OrdinalIgnoreCase))
                {
                    if (bucket.LruOrder.First.Next == null)
                    {
                        break;
                    }
                    candidate = bucket.LruOrder.First.Next.Value;
                }

                RemoveLruKey(bucket, candidate);
                if (bucket.KeyedObjects.TryGetValue(candidate, out var evicted))
                {
                    bucket.KeyedObjects.Remove(candidate);
                    DestroyUnityObject(evicted);
                }
            }
        }

        private static void EnforceHandleLruLimit(ScopeBucket bucket, int maxEntries, string protectedKey)
        {
            if (maxEntries <= 0)
            {
                return;
            }

            while (bucket.KeyedHandles.Count > maxEntries && bucket.LruOrder.First != null)
            {
                var candidate = bucket.LruOrder.First.Value;
                if (string.Equals(candidate, protectedKey, StringComparison.OrdinalIgnoreCase))
                {
                    if (bucket.LruOrder.First.Next == null)
                    {
                        break;
                    }
                    candidate = bucket.LruOrder.First.Next.Value;
                }

                RemoveLruKey(bucket, candidate);
                if (bucket.KeyedHandles.TryGetValue(candidate, out var evicted))
                {
                    bucket.KeyedHandles.Remove(candidate);
                    evicted?.Dispose();
                }
            }
        }
    }
}
