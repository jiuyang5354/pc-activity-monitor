using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Automation;
using System.Windows.Automation.Provider;
using System.Windows.Forms;

namespace PcActivityMonitor
{
    internal sealed class UiaVirtualNode
    {
        public string StableId;
        public string Name;
        public int ControlTypeId;
        public Rectangle ClientBounds;
        public bool IsSelected;
        public bool IsOffscreen;
        public Action InvokeAction;
    }

    internal sealed class UiaHostRoot : IRawElementProviderFragmentRoot, ISelectionProvider
    {
        private readonly Control _owner;
        private readonly string _hostName;
        private readonly int _hostControlTypeId;
        private readonly Func<List<UiaVirtualNode>> _nodeProvider;

        public UiaHostRoot(Control owner, string hostName, int hostControlTypeId, Func<List<UiaVirtualNode>> nodeProvider)
        {
            if (owner == null) throw new ArgumentNullException("owner");
            _owner = owner;
            _hostName = hostName ?? "";
            _hostControlTypeId = hostControlTypeId;
            _nodeProvider = nodeProvider;
        }

        public bool TryHandleWmGetObject(ref Message m)
        {
            if (m.Msg != 0x003D) return false;
            try
            {
                int objId = unchecked((int)m.LParam.ToInt64());
                if (objId != AutomationInteropProvider.RootObjectId) return false;
                if (_owner.IsDisposed || !_owner.IsHandleCreated) return false;
                m.Result = AutomationInteropProvider.ReturnRawElementProvider(_owner.Handle, m.WParam, m.LParam, this);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public ProviderOptions ProviderOptions
        {
            get { return ProviderOptions.ServerSideProvider; }
        }

        public IRawElementProviderSimple HostRawElementProvider
        {
            get
            {
                IntPtr hwnd = ReadOnUiThread(delegate
                {
                    return (_owner.IsDisposed || !_owner.IsHandleCreated) ? IntPtr.Zero : _owner.Handle;
                }, IntPtr.Zero);
                return hwnd == IntPtr.Zero ? null : AutomationInteropProvider.HostProviderFromHandle(hwnd);
            }
        }

        public IRawElementProviderFragmentRoot FragmentRoot
        {
            get { return this; }
        }

        public System.Windows.Rect BoundingRectangle
        {
            get
            {
                return ReadOnUiThread(delegate
                {
                    if (IsHostHiddenOrMinimizedUnsafe()) return System.Windows.Rect.Empty;
                    Rectangle rect = _owner.RectangleToScreen(_owner.ClientRectangle);
                    if (rect.Width <= 0 || rect.Height <= 0) return System.Windows.Rect.Empty;
                    return new System.Windows.Rect(rect.X, rect.Y, rect.Width, rect.Height);
                }, System.Windows.Rect.Empty);
            }
        }

        public int[] GetRuntimeId()
        {
            return null;
        }

        public object GetPropertyValue(int propertyId)
        {
            if (propertyId == AutomationElementIdentifiers.NameProperty.Id)
                return _hostName;
            if (propertyId == AutomationElementIdentifiers.ControlTypeProperty.Id)
                return _hostControlTypeId;
            if (propertyId == AutomationElementIdentifiers.IsControlElementProperty.Id)
                return true;
            if (propertyId == AutomationElementIdentifiers.IsContentElementProperty.Id)
                return true;
            if (propertyId == AutomationElementIdentifiers.IsEnabledProperty.Id)
                return IsHostEnabled();
            if (propertyId == AutomationElementIdentifiers.IsKeyboardFocusableProperty.Id)
                return ReadOnUiThread(delegate { return !_owner.IsDisposed && _owner.CanFocus; }, false);
            if (propertyId == AutomationElementIdentifiers.HasKeyboardFocusProperty.Id)
                return ReadOnUiThread(delegate { return !_owner.IsDisposed && _owner.Focused; }, false);
            if (propertyId == AutomationElementIdentifiers.IsOffscreenProperty.Id)
                return IsHostHiddenOrMinimized();
            return null;
        }

        public object GetPatternProvider(int patternId)
        {
            if (patternId == SelectionPatternIdentifiers.Pattern.Id && HasSelectableChildren())
                return this;
            return null;
        }

        public IRawElementProviderSimple[] GetEmbeddedFragmentRoots()
        {
            return null;
        }

        public void SetFocus()
        {
            PostInvoke(delegate
            {
                if (IsHostHiddenOrMinimizedUnsafe() || !_owner.CanFocus) return;
                Form top = _owner.FindForm();
                if (top != null && Form.ActiveForm == top)
                {
                    _owner.Focus();
                }
            });
        }

        public IRawElementProviderFragment Navigate(NavigateDirection direction)
        {
            if (direction == NavigateDirection.FirstChild)
            {
                List<UiaVirtualNode> nodes = GetNodes();
                return nodes.Count > 0 ? new UiaVirtualChild(this, nodes[0]) : null;
            }
            if (direction == NavigateDirection.LastChild)
            {
                List<UiaVirtualNode> nodes = GetNodes();
                return nodes.Count > 0 ? new UiaVirtualChild(this, nodes[nodes.Count - 1]) : null;
            }
            return null;
        }

        public IRawElementProviderFragment ElementProviderFromPoint(double x, double y)
        {
            UiaVirtualNode hit = ReadOnUiThread<UiaVirtualNode>(delegate
            {
                if (IsHostHiddenOrMinimizedUnsafe()) return null;
                List<UiaVirtualNode> nodes = GetNodesUnsafe();
                if (nodes.Count == 0) return null;
                Point clientPt = _owner.PointToClient(new Point((int)Math.Round(x), (int)Math.Round(y)));
                for (int i = nodes.Count - 1; i >= 0; i--)
                {
                    UiaVirtualNode node = nodes[i];
                    if (node == null || node.IsOffscreen) continue;
                    Rectangle clipped = Rectangle.Intersect(node.ClientBounds, _owner.ClientRectangle);
                    if (clipped.Width > 0 && clipped.Height > 0 && clipped.Contains(clientPt))
                        return node;
                }
                return null;
            }, null);

            return hit != null ? (IRawElementProviderFragment)new UiaVirtualChild(this, hit) : this;
        }

        public IRawElementProviderFragment GetFocus()
        {
            return null;
        }

        public bool CanSelectMultiple
        {
            get { return false; }
        }

        public bool IsSelectionRequired
        {
            get { return false; }
        }

        public IRawElementProviderSimple[] GetSelection()
        {
            List<UiaVirtualNode> nodes = GetNodes();
            var selected = new List<IRawElementProviderSimple>();
            for (int i = 0; i < nodes.Count; i++)
            {
                UiaVirtualNode node = nodes[i];
                if (node != null && node.IsSelected && IsSelectableControlType(node.ControlTypeId))
                    selected.Add(new UiaVirtualChild(this, node));
            }
            return selected.ToArray();
        }

        private bool HasSelectableChildren()
        {
            List<UiaVirtualNode> nodes = GetNodes();
            for (int i = 0; i < nodes.Count; i++)
            {
                if (nodes[i] != null && IsSelectableControlType(nodes[i].ControlTypeId))
                    return true;
            }
            return false;
        }

        internal bool IsHostEnabled()
        {
            return ReadOnUiThread(delegate { return !_owner.IsDisposed && _owner.Enabled; }, false);
        }

        internal bool IsHostHiddenOrMinimized()
        {
            return ReadOnUiThread(delegate { return IsHostHiddenOrMinimizedUnsafe(); }, true);
        }

        private bool IsHostHiddenOrMinimizedUnsafe()
        {
            if (_owner.IsDisposed || !_owner.IsHandleCreated || !_owner.Visible)
                return true;
            Form top = _owner.FindForm();
            if (top != null && (top.IsDisposed || !top.Visible || top.WindowState == FormWindowState.Minimized))
                return true;
            return false;
        }

        internal System.Windows.Rect ToScreenRect(Rectangle clientBounds, bool isOffscreen)
        {
            if (isOffscreen || clientBounds.Width <= 0 || clientBounds.Height <= 0)
                return System.Windows.Rect.Empty;
            return ReadOnUiThread(delegate
            {
                if (IsHostHiddenOrMinimizedUnsafe()) return System.Windows.Rect.Empty;
                Rectangle clipped = Rectangle.Intersect(clientBounds, _owner.ClientRectangle);
                if (clipped.Width <= 0 || clipped.Height <= 0)
                    return System.Windows.Rect.Empty;
                Rectangle screen = _owner.RectangleToScreen(clipped);
                if (screen.Width <= 0 || screen.Height <= 0)
                    return System.Windows.Rect.Empty;
                return new System.Windows.Rect(screen.X, screen.Y, screen.Width, screen.Height);
            }, System.Windows.Rect.Empty);
        }

        internal List<UiaVirtualNode> GetNodes()
        {
            return ReadOnUiThread(delegate { return GetNodesUnsafe(); }, new List<UiaVirtualNode>());
        }

        private List<UiaVirtualNode> GetNodesUnsafe()
        {
            if (_nodeProvider == null || _owner.IsDisposed || !_owner.IsHandleCreated || !_owner.Visible)
                return new List<UiaVirtualNode>();
            List<UiaVirtualNode> result = _nodeProvider();
            return result ?? new List<UiaVirtualNode>();
        }

        internal IRawElementProviderFragment NavigateSibling(string stableId, int delta)
        {
            List<UiaVirtualNode> nodes = GetNodes();
            if (nodes.Count == 0) return null;
            int idx = -1;
            for (int i = 0; i < nodes.Count; i++)
            {
                if (nodes[i] != null && string.Equals(nodes[i].StableId, stableId, StringComparison.Ordinal))
                {
                    idx = i;
                    break;
                }
            }
            if (idx < 0) return null;
            int target = idx + delta;
            if (target < 0 || target >= nodes.Count || nodes[target] == null) return null;
            return new UiaVirtualChild(this, nodes[target]);
        }

        internal void PostInvoke(Action action)
        {
            if (action == null || _owner.IsDisposed || !_owner.IsHandleCreated)
                return;
            try
            {
                _owner.BeginInvoke((MethodInvoker)delegate
                {
                    if (!_owner.IsDisposed && _owner.IsHandleCreated)
                    {
                        action();
                    }
                });
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private T ReadOnUiThread<T>(Func<T> getter, T fallback)
        {
            if (_owner.IsDisposed || !_owner.IsHandleCreated)
                return fallback;
            try
            {
                if (!_owner.InvokeRequired)
                    return getter();
                T result = fallback;
                _owner.Invoke((MethodInvoker)delegate
                {
                    if (!_owner.IsDisposed && _owner.IsHandleCreated)
                        result = getter();
                });
                return result;
            }
            catch (ObjectDisposedException) { return fallback; }
            catch (InvalidOperationException) { return fallback; }
        }

        internal static bool IsSelectableControlType(int controlTypeId)
        {
            return controlTypeId == ControlType.TabItem.Id ||
                controlTypeId == ControlType.ListItem.Id ||
                controlTypeId == ControlType.DataItem.Id;
        }

        internal static int StableHash(string text)
        {
            unchecked
            {
                uint hash = 2166136261u;
                if (text != null)
                {
                    for (int i = 0; i < text.Length; i++)
                    {
                        hash ^= (uint)text[i];
                        hash *= 16777619u;
                    }
                }
                return (int)hash;
            }
        }

        private sealed class UiaVirtualChild : IRawElementProviderFragment, IInvokeProvider, ISelectionItemProvider
        {
            private readonly UiaHostRoot _root;
            private readonly UiaVirtualNode _node;

            public UiaVirtualChild(UiaHostRoot root, UiaVirtualNode node)
            {
                _root = root;
                _node = node;
            }

            public ProviderOptions ProviderOptions
            {
                get { return ProviderOptions.ServerSideProvider; }
            }

            public IRawElementProviderSimple HostRawElementProvider
            {
                get { return null; }
            }

            public IRawElementProviderFragmentRoot FragmentRoot
            {
                get { return _root; }
            }

            public System.Windows.Rect BoundingRectangle
            {
                get { return _root.ToScreenRect(_node.ClientBounds, _node.IsOffscreen); }
            }

            public int[] GetRuntimeId()
            {
                return new int[] { AutomationInteropProvider.AppendRuntimeId, StableHash(_node.StableId) };
            }

            public object GetPropertyValue(int propertyId)
            {
                if (propertyId == AutomationElementIdentifiers.NameProperty.Id)
                    return _node.Name ?? "";
                if (propertyId == AutomationElementIdentifiers.ControlTypeProperty.Id)
                    return _node.ControlTypeId;
                if (propertyId == AutomationElementIdentifiers.AutomationIdProperty.Id)
                    return _node.StableId ?? "";
                if (propertyId == AutomationElementIdentifiers.IsControlElementProperty.Id)
                    return true;
                if (propertyId == AutomationElementIdentifiers.IsContentElementProperty.Id)
                    return true;
                if (propertyId == AutomationElementIdentifiers.IsEnabledProperty.Id)
                    return _root.IsHostEnabled();
                if (propertyId == AutomationElementIdentifiers.IsKeyboardFocusableProperty.Id)
                    return true;
                if (propertyId == AutomationElementIdentifiers.IsOffscreenProperty.Id)
                    return _node.IsOffscreen || _root.IsHostHiddenOrMinimized() || BoundingRectangle.IsEmpty;
                if (propertyId == AutomationElementIdentifiers.FrameworkIdProperty.Id)
                    return "WinForm";
                return null;
            }

            public object GetPatternProvider(int patternId)
            {
                if (patternId == InvokePatternIdentifiers.Pattern.Id && _node.InvokeAction != null)
                    return this;
                if (patternId == SelectionItemPatternIdentifiers.Pattern.Id && IsSelectableControlType(_node.ControlTypeId))
                    return this;
                return null;
            }

            public IRawElementProviderFragment Navigate(NavigateDirection direction)
            {
                if (direction == NavigateDirection.Parent) return _root;
                if (direction == NavigateDirection.NextSibling) return _root.NavigateSibling(_node.StableId, 1);
                if (direction == NavigateDirection.PreviousSibling) return _root.NavigateSibling(_node.StableId, -1);
                return null;
            }

            public IRawElementProviderSimple[] GetEmbeddedFragmentRoots()
            {
                return null;
            }

            public void SetFocus()
            {
                _root.SetFocus();
            }

            public void Invoke()
            {
                if (_node.InvokeAction != null)
                    _root.PostInvoke(_node.InvokeAction);
            }

            public bool IsSelected
            {
                get { return _node.IsSelected; }
            }

            public IRawElementProviderSimple SelectionContainer
            {
                get { return _root; }
            }

            public void Select()
            {
                Invoke();
            }

            public void AddToSelection()
            {
                Invoke();
            }

            public void RemoveFromSelection()
            {
            }
        }
    }
}
