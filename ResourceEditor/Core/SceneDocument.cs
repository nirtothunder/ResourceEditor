using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media.Media3D;

namespace ResourceEditor.Core
{
    public sealed class EditCommand
    {
        public string Title;
        public Action Do;
        public Action Undo;
    }

    /// <summary>Open scene: data + selection + Undo/Redo history.</summary>
    public sealed class SceneDocument
    {
        public Sc2Scene Scene;
        public bool IsModified;
        public EntityNode Selected;

        /// <summary>Scene geometry (.scg), may be null.</summary>
        public GeometryStore Geometry;

        /// <summary>Armor data from the vehicle XML, may be null.</summary>
        public ArmorData Armor;

        /// <summary>Scene materials / textures and the texture search root.</summary>
        public MaterialLibrary Materials;
        public string TextureRoot;

        /// <summary>True when other scenes were imported into this one (saving is blocked, resources differ).</summary>
        public bool HasImports;

        private readonly Stack<EditCommand> _undo = new Stack<EditCommand>();
        private readonly Stack<EditCommand> _redo = new Stack<EditCommand>();

        /// <summary>Argument: true if the tree structure changed.</summary>
        public event Action<bool> Changed;
        public event Action SelectionChanged;

        public SceneDocument(Sc2Scene scene)
        {
            Scene = scene;
        }

        public string Title
        {
            get { return string.IsNullOrEmpty(Scene.Path) ? "Untitled.sc2" : System.IO.Path.GetFileName(Scene.Path); }
        }

        public bool CanUndo { get { return _undo.Count > 0; } }
        public bool CanRedo { get { return _redo.Count > 0; } }

        public void Select(EntityNode n)
        {
            if (Selected == n) return;
            Selected = n;
            if (SelectionChanged != null) SelectionChanged();
        }

        private void Execute(EditCommand c, bool structural)
        {
            c.Do();
            _undo.Push(c);
            _redo.Clear();
            IsModified = true;
            if (Changed != null) Changed(structural);
        }

        public string UndoTitle { get { return _undo.Count > 0 ? _undo.Peek().Title : null; } }
        public string RedoTitle { get { return _redo.Count > 0 ? _redo.Peek().Title : null; } }

        public void Undo()
        {
            if (_undo.Count == 0) return;
            var c = _undo.Pop();
            c.Undo();
            _redo.Push(c);
            IsModified = true;
            EnsureSelectionValid();
            if (Changed != null) Changed(true);
        }

        public void Redo()
        {
            if (_redo.Count == 0) return;
            var c = _redo.Pop();
            c.Do();
            _undo.Push(c);
            IsModified = true;
            EnsureSelectionValid();
            if (Changed != null) Changed(true);
        }

        private void EnsureSelectionValid()
        {
            if (Selected == null) return;
            foreach (var e in Scene.AllEntities())
                if (e == Selected) return;
            Selected = null;
            if (SelectionChanged != null) SelectionChanged();
        }

        // ---------- Commands ----------

        public void Rename(EntityNode n, string newName)
        {
            string old = n.Name;
            if (old == newName) return;
            Execute(new EditCommand
            {
                Title = "Rename",
                Do = () => n.Name = newName,
                Undo = () => n.Name = old
            }, false);
        }

        public void SetTranslation(EntityNode n, Point3D p)
        {
            Point3D old = n.LocalTranslation;
            if (!n.HasTransform) return;
            if (old == p) return;
            Execute(new EditCommand
            {
                Title = "Move",
                Do = () => n.SetLocalTranslation(p),
                Undo = () => n.SetLocalTranslation(old)
            }, false);
        }

        public uint NextEntityId()
        {
            uint max = 0;
            foreach (var e in Scene.AllEntities())
            {
                uint id = e.Id;
                if (id > max) max = id;
            }
            return max + 1;
        }

        /// <summary>Generic undoable edit of archive data (the actions must be idempotent).</summary>
        public void Edit(string title, Action doIt, Action undoIt)
        {
            Execute(new EditCommand { Title = title, Do = doIt, Undo = undoIt }, false);
        }

        public void SetTransform(EntityNode n, TRS oldT, TRS newT)
        {
            Execute(new EditCommand
            {
                Title = "Transform",
                Do = () => n.SetLocalTRS(newT.Clone()),
                Undo = () => n.SetLocalTRS(oldT.Clone())
            }, false);
        }

        public EntityNode AddEntity(EntityNode parent)
        {
            return AddNode(EntityNode.CreateEmpty("Entity", Scene.IsV2), parent, null);
        }

        /// <summary>Adds a new node; worldPos (optional) is the wanted world position.</summary>
        public EntityNode AddNode(EntityNode node, EntityNode parent, System.Windows.Media.Media3D.Point3D? worldPos)
        {
            node.Archive.SetUInt("id", NextEntityId());
            if (worldPos.HasValue && node.HasTransform)
            {
                var p = worldPos.Value;
                if (parent != null)
                {
                    var pw = parent.StaticWorldMatrix();
                    if (pw.HasInverse) { pw.Invert(); p = pw.Transform(p); }
                }
                var trs = node.GetLocalTRS();
                trs.T = new[] { p.X, p.Y, p.Z };
                node.SetLocalTRS(trs);
            }
            node.Parent = parent;
            node.UpdateWorldKeys();
            Execute(new EditCommand
            {
                Title = "Add Entity",
                Do = () =>
                {
                    var list = parent == null ? Scene.Roots : parent.Children;
                    if (!list.Contains(node)) list.Add(node);
                },
                Undo = () =>
                {
                    var list = parent == null ? Scene.Roots : parent.Children;
                    list.Remove(node);
                }
            }, true);
            Select(node);
            return node;
        }

        /// <summary>Adds a group node (with the imported scene inside) under parent (null = scene root).</summary>
        public void ImportGroup(EntityNode group, EntityNode parent)
        {
            group.Parent = parent;
            Execute(new EditCommand
            {
                Title = "Import",
                Do = () =>
                {
                    var list = parent == null ? Scene.Roots : parent.Children;
                    if (!list.Contains(group)) list.Add(group);
                },
                Undo = () =>
                {
                    var list = parent == null ? Scene.Roots : parent.Children;
                    list.Remove(group);
                }
            }, true);
            HasImports = true;
            Select(group);
        }

        public void Delete(EntityNode n)
        {
            var parent = n.Parent;
            var list = parent == null ? Scene.Roots : parent.Children;
            int index = list.IndexOf(n);
            if (index < 0) return;
            Execute(new EditCommand
            {
                Title = "Delete",
                Do = () =>
                {
                    var l = parent == null ? Scene.Roots : parent.Children;
                    l.Remove(n);
                },
                Undo = () =>
                {
                    var l = parent == null ? Scene.Roots : parent.Children;
                    if (index <= l.Count) l.Insert(index, n); else l.Add(n);
                }
            }, true);
            if (Selected == n || IsDescendant(n, Selected)) { Selected = null; if (SelectionChanged != null) SelectionChanged(); }
        }

        private static bool IsDescendant(EntityNode root, EntityNode x)
        {
            if (x == null) return false;
            foreach (var d in root.Descendants()) if (d == x) return true;
            return false;
        }

        // ---------- Files ----------

        public void Save(string path)
        {
            if (HasImports)
                throw new NotSupportedException("This scene contains imported scenes and cannot be saved yet. Remove the imports or save the source scenes separately.");
            Scene.Save(path);
            IsModified = false;
            if (Changed != null) Changed(false);
        }
    }
}
