using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ArisStudio.Core
{
    // Only active requests own a key. Never reuse a token, even across preview resets.
    internal sealed class InFlightAssetLoads
    {
        private readonly Dictionary<string, long> tokens = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private long nextToken;

        public long Begin(string id) => tokens[id] = ++nextToken;
        public bool Contains(string id) => tokens.ContainsKey(id);
        public bool IsCurrent(string id, long token) => tokens.TryGetValue(id, out var current) && current == token;
        public void Invalidate(string id) => tokens.Remove(id);
        public void Clear() => tokens.Clear();

        public void Finish(string id, long token)
        {
            if (IsCurrent(id, token)) tokens.Remove(id);
        }
    }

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
        public TextAsset AtlasTextAsset;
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

            RuntimeAssetRegistry.DestroyUnityObject(AtlasTextAsset);
            AtlasTextAsset = null;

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
            public readonly LinkedList<string> ObjectLruOrder = new LinkedList<string>();
            public readonly Dictionary<string, LinkedListNode<string>> ObjectLruNodes =
                new Dictionary<string, LinkedListNode<string>>(StringComparer.OrdinalIgnoreCase);
            public readonly LinkedList<string> HandleLruOrder = new LinkedList<string>();
            public readonly Dictionary<string, LinkedListNode<string>> HandleLruNodes =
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
                RemoveLruKey(bucket.ObjectLruOrder, bucket.ObjectLruNodes, key);
                return;
            }

            bucket.KeyedObjects[key] = asset;
            TouchLruKey(bucket.ObjectLruOrder, bucket.ObjectLruNodes, key);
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
                RemoveLruKey(bucket.HandleLruOrder, bucket.HandleLruNodes, key);
                return;
            }

            bucket.KeyedHandles[key] = handle;
            TouchLruKey(bucket.HandleLruOrder, bucket.HandleLruNodes, key);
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

            if (scopes.TryGetValue(scope, out var bucket))
            {
                if (bucket.KeyedObjects.ContainsKey(key))
                {
                    TouchLruKey(bucket.ObjectLruOrder, bucket.ObjectLruNodes, key);
                }
                if (bucket.KeyedHandles.ContainsKey(key))
                {
                    TouchLruKey(bucket.HandleLruOrder, bucket.HandleLruNodes, key);
                }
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

            RemoveLruKey(bucket.ObjectLruOrder, bucket.ObjectLruNodes, key);
            RemoveLruKey(bucket.HandleLruOrder, bucket.HandleLruNodes, key);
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

            bucket.ObjectLruNodes.Clear();
            bucket.ObjectLruOrder.Clear();
            bucket.HandleLruNodes.Clear();
            bucket.HandleLruOrder.Clear();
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

        private static void TouchLruKey(
            LinkedList<string> order,
            Dictionary<string, LinkedListNode<string>> nodes,
            string key)
        {
            if (nodes.TryGetValue(key, out var existingNode))
            {
                order.Remove(existingNode);
                order.AddLast(existingNode);
                return;
            }

            var node = order.AddLast(key);
            nodes[key] = node;
        }

        private static void RemoveLruKey(
            LinkedList<string> order,
            Dictionary<string, LinkedListNode<string>> nodes,
            string key)
        {
            if (nodes.TryGetValue(key, out var node))
            {
                order.Remove(node);
                nodes.Remove(key);
            }
        }

        private static void EnforceObjectLruLimit(ScopeBucket bucket, int maxEntries, string protectedKey)
        {
            if (maxEntries <= 0)
            {
                return;
            }

            while (bucket.KeyedObjects.Count > maxEntries && bucket.ObjectLruOrder.First != null)
            {
                var candidate = bucket.ObjectLruOrder.First.Value;
                if (string.Equals(candidate, protectedKey, StringComparison.OrdinalIgnoreCase))
                {
                    if (bucket.ObjectLruOrder.First.Next == null)
                    {
                        break;
                    }
                    candidate = bucket.ObjectLruOrder.First.Next.Value;
                }

                RemoveLruKey(bucket.ObjectLruOrder, bucket.ObjectLruNodes, candidate);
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

            while (bucket.KeyedHandles.Count > maxEntries && bucket.HandleLruOrder.First != null)
            {
                var candidate = bucket.HandleLruOrder.First.Value;
                if (string.Equals(candidate, protectedKey, StringComparison.OrdinalIgnoreCase))
                {
                    if (bucket.HandleLruOrder.First.Next == null)
                    {
                        break;
                    }
                    candidate = bucket.HandleLruOrder.First.Next.Value;
                }

                RemoveLruKey(bucket.HandleLruOrder, bucket.HandleLruNodes, candidate);
                if (bucket.KeyedHandles.TryGetValue(candidate, out var evicted))
                {
                    bucket.KeyedHandles.Remove(candidate);
                    evicted?.Dispose();
                }
            }
        }
    }
}
