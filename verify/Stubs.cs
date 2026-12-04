// Minimal stand-ins for WinForms and the Navisworks API, used ONLY to type-check the
// plugin sources on Linux. Signatures mirror the real APIs for every member the plugin
// touches. Nothing here ships.
#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;

namespace System.Drawing
{
    public class Font { public Font(string family, float size) { } }
    public static class SystemColors
    {
        public static Color Control => Color.Gray;
        public static Color GrayText => Color.Gray;
    }

    public enum ContentAlignment { TopLeft = 1, TopCenter = 2, TopRight = 4, MiddleLeft = 16, MiddleCenter = 32, MiddleRight = 64, BottomLeft = 256, BottomCenter = 512, BottomRight = 1024 }
}

namespace System.Windows.Forms
{
    public struct Padding { public Padding(int all) { All = all; } public Padding(int l, int t, int r, int b) { All = l; } public int All; }
    public struct Message { public IntPtr HWnd; public int Msg; public IntPtr WParam; public IntPtr LParam; }

    public enum DockStyle { None, Top, Bottom, Left, Right, Fill }

    [Flags]
    public enum AnchorStyles { None = 0, Top = 1, Bottom = 2, Left = 4, Right = 8 }
    public enum SizeType { AutoSize, Absolute, Percent }
    public enum FormStartPosition { Manual, CenterScreen, WindowsDefaultLocation, WindowsDefaultBounds, CenterParent }

    public enum Keys
    {
        None = 0, LButton = 1, RButton = 2, MButton = 4, Back = 8, Tab = 9, Escape = 27, Space = 32,
        PageUp = 33, PageDown = 34, End = 35, Home = 36,
        Left = 37, Up = 38, Right = 39, Down = 40,
        A = 65, B = 66, C = 67, D = 68, E = 69, F = 70, G = 71, H = 72, I = 73,
        J = 74, K = 75, L = 76, M = 77, N = 78, O = 79, P = 80, Q = 81, R = 82,
        S = 83, T = 84, U = 85, V = 86, W = 87, X = 88, Y = 89, Z = 90,
        D0 = 48, D1 = 49, D2 = 50, D3 = 51, D4 = 52, D5 = 53,
        F1 = 112, F8 = 119, F12 = 123,
        Oemplus = 187, Oemcomma = 188, OemMinus = 189, OemPeriod = 190,
        OemOpenBrackets = 219, OemCloseBrackets = 221,
        ShiftKey = 16, ControlKey = 17, Menu = 18,
        LShiftKey = 160, RShiftKey = 161, LControlKey = 162, RControlKey = 163,
    }

    public delegate void KeyEventHandler(object sender, KeyEventArgs e);

    public class KeyEventArgs : EventArgs
    {
        public KeyEventArgs(Keys keyData) { KeyCode = keyData; }
        public Keys KeyCode { get; }
    }

    public class ControlCollection
    {
        private readonly List<Control> items = new();
        private readonly Control owner;

        public ControlCollection(Control owner) { this.owner = owner; }

        public void Add(Control control)
        {
            items.Add(control);
            control.AttachTo(owner);
        }

        public void Add(Control control, int column, int row) => Add(control);
    }

    public class Control : IDisposable
    {
        public string Text { get; set; } = string.Empty;
        public DockStyle Dock { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public bool Enabled { get; set; } = true;
        public bool IsHandleCreated { get; set; } = true;
        public event EventHandler? Resize;
        public void RaiseResize() => Resize?.Invoke(this, EventArgs.Empty);
        public AnchorStyles Anchor { get; set; }
        public Point Location { get; set; }
        public Size Size { get; set; }
        public void SetBounds(int x, int y, int width, int height)
        {
            Location = new Point(x, y);
            Size = new Size(width, height);
            Width = width;
            Height = height;
        }
        public Color ForeColor { get; set; }
        public bool AutoSize { get; set; }
        public AutoSizeMode AutoSizeMode { get; set; }
        public bool AutoScroll { get; set; }
        public ContentAlignment TextAlign { get; set; }
        public Padding Padding { get; set; }
        public Padding Margin { get; set; }
        public bool TabStop { get; set; }
        public Font? Font { get; set; }
        public Color BackColor { get; set; }
        public Size ClientSize { get; set; } = new Size(260, 400);
        public Size MinimumSize { get; set; }
        public IntPtr Handle { get; }
        public bool IsDisposed { get; private set; }
        public ControlCollection Controls { get; }

        public Control() { Controls = new ControlCollection(this); }

        /// <summary>Parenting, so the panel's fit-to-host behaviour can be exercised.</summary>
        public Control? Parent { get; private set; }

        public event EventHandler? ClientSizeChanged;

        internal void AttachTo(Control parent)
        {
            Parent = parent;
            OnParentChanged(EventArgs.Empty);
        }

        /// <summary>Resizes the host and tells its children, as WinForms would.</summary>
        public void ResizeClient(int width, int height)
        {
            ClientSize = new Size(width, height);
            Width = width;
            Height = height;
            ClientSizeChanged?.Invoke(this, EventArgs.Empty);
        }

        protected virtual void OnParentChanged(EventArgs e) { }
        public event EventHandler<KeyEventArgs>? KeyDown;
        public event EventHandler<KeyEventArgs>? KeyUp;
        public Point PointToScreen(Point p) => p;
        public bool Focus() => true;
        public Control? TopLevelControl => null;
        public void CreateControl() { }
        public void Dispose() { Dispose(true); }
        protected virtual void Dispose(bool disposing) { IsDisposed = true; }
        protected virtual bool ProcessCmdKey(ref Message msg, Keys keyData) => false;
        protected virtual void OnKeyDown(KeyEventArgs e) => KeyDown?.Invoke(this, e);
        protected virtual void OnKeyUp(KeyEventArgs e) => KeyUp?.Invoke(this, e);
    }

    public interface IWin32Window { IntPtr Handle { get; } }

    public class Label : Control { }
    public class Button : Control
    {
        public DialogResult DialogResult { get; set; }
        public event EventHandler? Click;
        protected void Raise() => Click?.Invoke(this, EventArgs.Empty);
    }
    public class CheckBox : Control
    {
        public bool Checked { get; set; }
        public event EventHandler? CheckedChanged;
    }

    public class UserControl : Control { }

    public enum ComboBoxStyle { Simple, DropDown, DropDownList }

    public class ComboBoxItemCollection
    {
        private readonly List<object> items = new();
        public void Add(object item) => items.Add(item);
        public int Count => items.Count;
    }

    public class ComboBox : Control
    {
        public ComboBoxItemCollection Items { get; } = new();
        public int SelectedIndex { get; set; } = -1;
        public ComboBoxStyle DropDownStyle { get; set; }
        public event EventHandler? SelectedIndexChanged;
    }

    public class NumericUpDown : Control
    {
        public decimal Minimum { get; set; }
        public decimal Maximum { get; set; }
        public decimal Value { get; set; }
        public int DecimalPlaces { get; set; }
        public decimal Increment { get; set; }
        public event EventHandler? ValueChanged;
    }

    public class ColumnStyle { public ColumnStyle(SizeType type, float width) { } }
    public class ColumnStyleCollection { public void Add(ColumnStyle style) { } }
    public class RowStyle
    {
        public RowStyle(SizeType type) { }
        public RowStyle(SizeType type, float height) { }
    }
    public class RowStyleCollection { public void Add(RowStyle style) { } }

    public enum ScrollBars { None, Horizontal, Vertical, Both }
    public enum AutoSizeMode { GrowOnly, GrowAndShrink }
    public enum BorderStyle { None, FixedSingle, Fixed3D }

    public class TextBox : Control
    {
        public bool Multiline { get; set; }
        public bool ReadOnly { get; set; }
        public bool WordWrap { get; set; }
        public ScrollBars ScrollBars { get; set; }
        public BorderStyle BorderStyle { get; set; }
    }

    public class TableLayoutPanel : Control
    {
        public int ColumnCount { get; set; }
        public int RowCount { get; set; }
        public ColumnStyleCollection ColumnStyles { get; } = new();
        public RowStyleCollection RowStyles { get; } = new();
        public void SetColumnSpan(Control control, int span) { }
    }

    public enum FlowDirection { LeftToRight, TopDown, RightToLeft, BottomUp }

    public class FlowLayoutPanel : Control
    {
        public FlowDirection FlowDirection { get; set; }
        public bool WrapContents { get; set; }
    }

    public enum FormBorderStyle { None, FixedSingle, Fixed3D, FixedDialog, Sizable, FixedToolWindow, SizableToolWindow }
    public enum DialogResult { None, OK, Cancel }

    public class ScrollProperties
    {
        public bool Enabled { get; set; } = true;
        public bool Visible { get; set; } = true;
        public int Maximum { get; set; }
    }

    public class ListBox : Control
    {
        public System.Collections.Generic.List<object> Items { get; } = new();
        public int SelectedIndex { get; set; } = -1;
    }

    public class Panel : Control
    {
        public ScrollProperties HorizontalScroll { get; } = new();
        public ScrollProperties VerticalScroll { get; } = new();
        public Size AutoScrollMinSize { get; set; }

        /// <summary>Where the scrolled content currently sits. Zero means "not scrolled".</summary>
        public Point AutoScrollPosition { get; set; }

        public Rectangle DisplayRectangle =>
            new Rectangle(AutoScrollPosition.X, AutoScrollPosition.Y, ClientSize.Width, ClientSize.Height);

        /// <summary>
        /// Stands in for the WinForms scroll-into-view path. The base version scrolls in
        /// BOTH axes - which is the behaviour that cut the left edge off the buttons - so a
        /// panel that refuses the horizontal component must override it.
        /// </summary>
        protected virtual Point ScrollToControl(Control activeControl) =>
            new Point(-activeControl.Location.X, -activeControl.Location.Y);

        /// <summary>Test seam: runs the scroll-into-view path the way WinForms would.</summary>
        public Point ScrollIntoViewFor(Control activeControl) => ScrollToControl(activeControl);
    }

    public class FormClosingEventArgs : EventArgs { }
    public class FormClosedEventArgs : EventArgs { }

    public class Form : Control
    {
        public FormStartPosition StartPosition { get; set; }
        public Button? AcceptButton { get; set; }
        public bool KeyPreview { get; set; }
        public event EventHandler<FormClosingEventArgs>? FormClosing;
        public event EventHandler<FormClosedEventArgs>? FormClosed;
        public void Show(IWin32Window owner) { }
        public void Show() { }
        public FormBorderStyle FormBorderStyle { get; set; }
        public bool MinimizeBox { get; set; }
        public bool MaximizeBox { get; set; }
        public void Close() { }
        public event KeyEventHandler? KeyDown;
        public void RaiseKeyDown(KeyEventArgs e) => KeyDown?.Invoke(this, e);
        public DialogResult ShowDialog(Control owner) => DialogResult.OK;
        public DialogResult ShowDialog() => DialogResult.OK;
        public void Activate() { }
    }

    public class Timer : IDisposable
    {
        public int Interval { get; set; }
        public event EventHandler? Tick;
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }

    public static class Cursor2 { }

    public static class Cursor
    {
        public static Point Position { get; set; }
        public static Rectangle Clip { get; set; }
        public static void Hide() { }
        public static void Show() { }
    }

    public static class Clipboard
    {
        /// <summary>Captured so a test can assert the exact payload, whitespace included.</summary>
        public static string LastText { get; private set; } = string.Empty;

        public static void SetText(string text) { LastText = text; }
    }
}

namespace Autodesk.Navisworks.Api
{
    public struct Point3D
    {
        public Point3D(double x, double y, double z) { X = x; Y = y; Z = z; }
        public double X { get; }
        public double Y { get; }
        public double Z { get; }
        public static Point3D operator +(Point3D p, Vector3D v) => new(p.X + v.X, p.Y + v.Y, p.Z + v.Z);
        public static Vector3D operator -(Point3D a, Point3D b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    }

    public struct Vector3D
    {
        public Vector3D(double x, double y, double z) { X = x; Y = y; Z = z; }
        public double X { get; }
        public double Y { get; }
        public double Z { get; }
        public bool IsZero => X == 0 && Y == 0 && Z == 0;
        public Vector3D Cross(Vector3D other) => new(
            (Y * other.Z) - (Z * other.Y),
            (Z * other.X) - (X * other.Z),
            (X * other.Y) - (Y * other.X));
        public Vector3D Normalize()
        {
            var len = Math.Sqrt((X * X) + (Y * Y) + (Z * Z));
            return len == 0 ? this : new Vector3D(X / len, Y / len, Z / len);
        }
        public static Vector3D Zero => new(0, 0, 0);
        public static Vector3D UnitX => new(1, 0, 0);
        public static Vector3D UnitY => new(0, 1, 0);
        public static Vector3D UnitZ => new(0, 0, 1);
        public static Vector3D operator +(Vector3D a, Vector3D b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vector3D operator -(Vector3D a, Vector3D b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vector3D operator *(Vector3D v, double s) => new(v.X * s, v.Y * s, v.Z * s);
    }

    public struct Color
    {
        private Color(byte r, byte g, byte b) { R = r; G = g; B = b; }
        public byte R { get; }
        public byte G { get; }
        public byte B { get; }
        public static Color FromByteRGB(byte r, byte g, byte b) => new(r, g, b);
        public static Color Red => FromByteRGB(255, 0, 0);
        public static Color White => FromByteRGB(255, 255, 255);
    }

    public struct Point2D
    {
        public Point2D(double x, double y) { X = x; Y = y; }
        public double X { get; }
        public double Y { get; }
        public static Point2D Origin => new(0, 0);
    }

    public class TextFontInfo
    {
        public TextFontInfo(string typeface, int size, int weight, bool italic, bool underline) { }
    }

    public class Graphics
    {
        public void Text2D(TextFontInfo font, string text, Point2D origin, int offsetX, int offsetY) { }
        public void Color(Color colour, double alpha) { }
        public void LineWidth(double width) { }
        public void Cuboid(Point3D origin, Vector3D x, Vector3D y, Vector3D z, bool filled) { }
        public void Line(Point2D from, Point2D to) { }
        public void BeginWindowContext() { }
        public void EndWindowContext() { }
        public void DepthTest(bool on) { }
        public void DepthMask(bool on) { }
        public void Line(Point3D start, Point3D end) { }
        public Size WindowSize { get; set; } = new Size(1920, 1080);
        public int WindowWidth => WindowSize.Width;
        public int WindowHeight => WindowSize.Height;
    }

    public class VariantData
    {
        public bool IsDisplayString => true;
        public bool IsIdentifierString => false;
        public bool IsDateTime => false;
        // A realistic Revit element id, with the padding some exporters add, so the test
        // exercises the trim as well as the extraction.
        public string ToDisplayString() => " 31085041 ";
        public string ToIdentifierString() => " 31085041 ";
        public DateTime ToDateTime() => DateTime.MinValue;
    }

    public class DataProperty
    {
        public string Name => "LcRevitPropertyElementId";
        public string DisplayName => "Value";
        public VariantData Value { get; } = new();
    }

    public class DataPropertyCollection : List<DataProperty> { }

    public class PropertyCategory
    {
        public string Name => "LcRevitData_ElementId";
        public string DisplayName => "Element ID";
        public DataPropertyCollection Properties { get; } = new() { new DataProperty() };
    }

    public class PropertyCategoryCollection : List<PropertyCategory> { }

    public class PickItemResult
    {
        public ModelItem? ModelItem { get; set; }
        public Point3D Point { get; set; }
    }

    // A class in the real API, not a struct, and Min/Max/Center are Point3D while Size is
    // a Vector3D. Only the members the plugin actually calls are modelled.
    public class BoundingBox3D
    {
        public BoundingBox3D(Point3D min, Point3D max) { Min = min; Max = max; }
        public Point3D Min { get; }
        public Point3D Max { get; }
        public Point3D Center => new((Min.X + Max.X) / 2, (Min.Y + Max.Y) / 2, (Min.Z + Max.Z) / 2);

        public Point3D ClosestPoint(Point3D p) => new(
            Math.Min(Math.Max(p.X, Min.X), Max.X),
            Math.Min(Math.Max(p.Y, Min.Y), Max.Y),
            Math.Min(Math.Max(p.Z, Min.Z), Max.Z));
    }

    public class ModelItem
    {
        // Settable in the stub so a test can build a stack of concentric shells and assert
        // the Tab cycle orders them near-to-far.
        public BoundingBox3D Box { get; set; } = new(new Point3D(0, 0, 0), new Point3D(100, 100, 40));
        public BoundingBox3D BoundingBox() => Box;
        public string DisplayName { get; set; } = "Pipe Types";
        public string ClassDisplayName { get; set; } = "Pipe";
        public bool HasGeometry { get; set; }
        public ModelItem? Parent { get; set; }
        public bool IsHidden { get; set; }

        // The three flags Navisworks uses to describe what a node IS, as opposed to what
        // it contains. Selection resolution is decided from these.
        public bool IsLayer { get; set; }
        public bool IsComposite { get; set; }
        public bool IsInsert { get; set; }

        /// <summary>
        /// Stands in for Autodesk's FindFirstObjectAncestor, whose answer comes out of the
        /// loaded model and cannot be derived from the stub tree. A test sets it to whatever
        /// Navisworks reports for the shape being modelled, including null.
        /// </summary>
        public ModelItem? FirstObjectAncestor { get; set; }

        public ModelItem? FindFirstObjectAncestor() => FirstObjectAncestor;

        public List<ModelItem> ChildList { get; } = new();

        public IEnumerable<ModelItem> AncestorsAndSelf
        {
            get
            {
                for (var node = this; node is not null; node = node.Parent)
                {
                    yield return node;
                }
            }
        }

        public IEnumerable<ModelItem> Children => ChildList;

        public IEnumerable<ModelItem> Descendants
        {
            get
            {
                foreach (var child in ChildList)
                {
                    yield return child;
                    foreach (var deeper in child.Descendants)
                    {
                        yield return deeper;
                    }
                }
            }
        }

        public PropertyCategoryCollection PropertyCategories { get; } = new() { new PropertyCategory() };
    }

    public class ModelItemCollection : List<ModelItem> { }

    public class SavedItem
    {
        public string DisplayName { get; set; } = string.Empty;
    }

    public class SavedViewpoint : SavedItem
    {
        public SavedViewpoint(Viewpoint viewpoint) { Viewpoint = viewpoint; }
        public Viewpoint Viewpoint { get; }
    }

    public class Model { public ModelItem RootItem { get; } = new(); }

    public class DocumentModels
    {
        public int Count { get; set; } = 1;
        public Model this[int index] => new();
        public event EventHandler<EventArgs>? CollectionChanged;
        public void RaiseCollectionChanged() => CollectionChanged?.Invoke(this, EventArgs.Empty);

        /// <summary>Records every call so the tests can assert the ancestor rule.</summary>
        public List<(ModelItem Item, bool Value)> HideCalls { get; } = new();
        public int ResetAllHiddenCalls { get; private set; }

        public void SetHidden(IEnumerable<ModelItem> items, bool value)
        {
            if (items is null) throw new ArgumentNullException(nameof(items));
            foreach (var item in items)
            {
                item.IsHidden = value;
                HideCalls.Add((item, value));
            }
        }

        public void ResetAllHidden() => ResetAllHiddenCalls++;
    }

    /// <summary>
    /// Undo grouping. The real one requires Commit before Dispose, so the stub asserts it -
    /// forgetting Commit is a silent no-op in Navisworks and worth catching here.
    /// </summary>
    public class Transaction : IDisposable
    {
        public bool IsCommitted { get; private set; }
        public static int Uncommitted { get; private set; }
        public Transaction() { Uncommitted++; }
        public void Commit() { IsCommitted = true; Uncommitted--; }
        public void Dispose() { }
    }

    public enum CameraMode { Free, FirstPerson, Orbit }
    // The members the plugin names. FullNavigationWheel is here because W is Navisworks'
    // own shortcut for it, which is how a wheel appeared after Escape.
    public enum Tool
    {
        None = 0,
        Select = 1,
        Orbit = 500,
        NavigateWalk = 603,
        NavigateFly = 604,
        FullNavigationWheel = 650,
        CustomToolPlugin = 700,
    }
    public enum ViewpointProjection { Perspective, Orthographic }

    [Flags]
    public enum ViewRedrawRequests { None = 0, Render = 1, OverlayRender = 2, All = 3 }

    public class NativeHandle : IDisposable
    {
        public bool IsDisposed { get; private set; }
        public void Dispose() { IsDisposed = true; }
    }

    public class Viewpoint : NativeHandle
    {
        public Point3D Position { get; set; }
        public bool HasFocalDistance => true;
        public double FocalDistance => 5000;
        public CameraMode ViewerCameraMode { get; set; }
        public Tool Tool { get; set; }
        public double LinearSpeed { get; set; }
        public double AngularSpeed { get; set; }

        // PivotPoint and HasPivotPoint are deliberately ABSENT. Navisworks 2026 removed
        // them from Viewpoint, so anything here that still reaches for one would compile
        // against this stub and then fail to compile for 2026 - which is the whole problem
        // this stub exists to catch early.

        /// <summary>
        /// The camera orientation. Driven by AlignDirection so a test can model a real
        /// viewpoint: point it somewhere, then read the matrix back the way the plugin does.
        /// </summary>
        public Rotation3D Rotation { get; set; } = Rotation3D.Identity;

        public void AlignDirection(Vector3D direction) { Rotation = Rotation3D.Looking(direction); }
        public void AlignUp(Vector3D up) { }
        public Viewpoint CreateCopy() => new() { Position = Position, Rotation = Rotation };
    }

    /// <summary>
    /// Stands in for the quaternion. The tests never look inside it - they go through
    /// Matrix3, exactly as the plugin does - so it only has to carry a direction.
    /// </summary>
    public class Rotation3D
    {
        public Vector3D Direction { get; set; } = Vector3D.UnitX;
        public static Rotation3D Identity => new();
        public static Rotation3D Looking(Vector3D direction) => new() { Direction = direction };
    }

    /// <summary>
    /// A 3x3 built from a rotation. The layout here is one arbitrary choice out of six, and
    /// that is the point: the plugin must not assume this one. It puts the direction in
    /// ROW 2, which is not where a first guess would look.
    /// </summary>
    public class Matrix3
    {
        private readonly double[] values = new double[9];

        public Matrix3(Rotation3D rotation)
        {
            var d = rotation is null ? Vector3D.UnitX : rotation.Direction;

            // Rows 0 and 1 hold something plausible but wrong, so a plugin reading the
            // first row it finds gets a direction that is not the camera's.
            values[0] = 0.0; values[1] = 0.0; values[2] = 1.0;
            values[3] = -d.Y; values[4] = d.X; values[5] = 0.0;
            values[6] = d.X; values[7] = d.Y; values[8] = d.Z;
        }

        public double Get(int row, int column) => values[(row * 3) + column];
    }

    public class ProjectionResult
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Depth { get; set; }
    }

    public class DocumentTool
    {
        public Tool Value { get; set; } = Tool.None;
    }

    public class DocumentCurrentSelection
    {
        public ModelItemCollection SelectedItems { get; } = new();
        public bool IsEmpty => SelectedItems.Count == 0;
        public void Clear() => SelectedItems.Clear();
        public void Add(ModelItem item) => SelectedItems.Add(item);
        public void CopyFrom(ModelItemCollection items)
        {
            SelectedItems.Clear();
            SelectedItems.AddRange(items);
        }
        public void SelectAll() { }
    }

    public class DocumentSavedViewpoints
    {
        public void AddCopy(SavedItem item) { }
        public void Clear() { }
    }

    public class View
    {
        public int Width => 1920;
        public int Height => 1080;
        /// <summary>What the next exact pick returns. Null means "nothing there".</summary>
        public static PickItemResult? NextPick { get; set; } = new() { ModelItem = new ModelItem() };

        /// <summary>What the next column pick returns, in deliberately scrambled order.</summary>
        public static ModelItemCollection? NextColumn { get; set; }

        public PickItemResult? PickItemFromPoint(int x, int y) => NextPick;

        public ModelItemCollection? PickItemsFromRectangle(
            int x, int y, int width, int height, bool containedOnly, bool asRendered) => NextColumn;
        public ProjectionResult ProjectPoint(Point3D point, bool a, bool b) => new() { X = 640, Y = 400 };
        public void StartInteractive() { }
        public void EndInteractive() { }
        public void RequestDelayedRedraw(ViewRedrawRequests requests) { }
        public string GetClippingPlanes() => string.Empty;
        public bool TrySetClippingPlanes(string json) => true;
    }

    public class DocumentCurrentViewpoint
    {
        public Viewpoint Value { get; } = new();
        public Viewpoint CreateCopy() => new();
        public void CopyFrom(Viewpoint viewpoint) { }
    }

    public class Document
    {
        public DocumentCurrentViewpoint CurrentViewpoint { get; } = new();
        public View ActiveView { get; } = new();
        public DocumentModels Models { get; } = new();
        public DocumentCurrentSelection CurrentSelection { get; } = new();
        public DocumentSavedViewpoints SavedViewpoints { get; } = new();
        public Transaction BeginTransaction(string displayName) => new();
        public bool IsClear { get; set; }
        public DocumentTool Tool { get; } = new();
    }

    public class MainWindowStub : System.Windows.Forms.IWin32Window { public IntPtr Handle => IntPtr.Zero; }
    public class GuiStub { public MainWindowStub MainWindow { get; } = new(); }

    public class DocumentEventArgs : EventArgs
    {
        public DocumentEventArgs(Document document) { Document = document; }
        public Document Document { get; }
    }

    public static class Application
    {
        public static event EventHandler<DocumentEventArgs>? DocumentAdded;
        public static void RaiseDocumentAdded(Document document) =>
            DocumentAdded?.Invoke(null, new DocumentEventArgs(document));

        public static Document? ActiveDocument { get; } = new();
        public static GuiStub? Gui { get; } = new();
        public static bool IsAutomated => false;
        public static ApplicationParts.ApplicationPlugins Plugins { get; } = new();
    }
}

namespace Autodesk.Navisworks.Api.Plugins
{
    public enum AddInLocation { AddIn, Export, Import }

    [AttributeUsage(AttributeTargets.Class)]
    public class PluginAttribute : Attribute
    {
        public PluginAttribute(string name, string developerId) { }
        public string DisplayName { get; set; } = string.Empty;
        public string ToolTip { get; set; } = string.Empty;
    }

    [AttributeUsage(AttributeTargets.Class)]
    public class AddInPluginAttribute : Attribute
    {
        public AddInPluginAttribute(AddInLocation location) { }
        public bool LoadForCanExecute { get; set; }
        public bool CanToggle { get; set; }
        public bool CallCanExecute { get; set; }

        /// <summary>Path to a 16x16 image, relative to the folder holding the plugin DLL.</summary>
        public string Icon { get; set; } = string.Empty;

        /// <summary>Path to a 32x32 image, relative to the folder holding the plugin DLL.</summary>
        public string LargeIcon { get; set; } = string.Empty;

        /// <summary>Accelerator, e.g. "Ctrl+Shift+W".</summary>
        public string Shortcut { get; set; } = string.Empty;
    }

    public abstract class Plugin { }

    public abstract class AddInPlugin : Plugin
    {
        public abstract int Execute(params string[] parameters);
    }

    [AttributeUsage(AttributeTargets.Class)]
    public class DockPanePluginAttribute : Attribute
    {
        public DockPanePluginAttribute(int width, int height) { }
        public bool AutoScroll { get; set; }
        public int MinimumHeight { get; set; }
        public int MinimumWidth { get; set; }
    }

    public abstract class DockPanePlugin : Plugin
    {
        public bool Visible { get; set; }
        public virtual System.Windows.Forms.Control CreateControlPane() => new();
        public virtual void DestroyControlPane(System.Windows.Forms.Control pane) { }
    }

    public abstract class EventWatcherPlugin : Plugin
    {
        public abstract void OnLoaded();
        public abstract void OnUnloading();
    }

    public abstract class RenderPlugin : Plugin
    {
        public virtual void Render(View view, Graphics graphics) { }
        public virtual void OverlayRender(View view, Graphics graphics) { }

        /// <summary>Autodesk: "Should return bounding box of any additional model space
        /// geometry that will be rendered so that near/far clipping planes can be adjusted
        /// accordingly."</summary>
        public virtual BoundingBox3D MakeRenderBoundingBox(View view) =>
            new(new Point3D(0, 0, 0), new Point3D(0, 0, 0));
    }

    public class DockPanePluginRecord : ApplicationParts.PluginRecord { }
}

namespace Autodesk.Navisworks.Api.Interop.ComApi
{
    public enum nwEObjectType { eObjectType_nwLUnitVec3f, eObjectType_nwLPlane3f, eObjectType_nwOpView }

    public interface InwLUnitVec3f { void SetValue(double x, double y, double z); }
    public interface InwLPlane3f { void SetValue(InwLUnitVec3f normal, double distance); InwLUnitVec3f GetNormal(); double distance(); }
    public interface InwOaClipPlane { InwLPlane3f Plane { get; set; } bool Enabled { get; set; } }

    public interface InwClippingPlaneColl2
    {
        int Count { get; }
        void CreatePlane(int index);
        object this[int index] { get; }
    }

    public interface InwOpView2 { InwClippingPlaneColl2 ClippingPlanes(); }
    public interface InwOpState10 { InwOpView2 CurrentView { get; } object ObjectFactory(nwEObjectType type, object? p1, object? p2); }
}

namespace Autodesk.Navisworks.Api.ComApi
{
    using Autodesk.Navisworks.Api.Interop.ComApi;
    public static class ComApiBridge
    {
        public static InwOpState10? State => null;
    }
}

namespace Autodesk.Navisworks.Api.ApplicationParts
{
    using Autodesk.Navisworks.Api.Plugins;

    public class PluginRecord
    {
        public bool IsEnabled => true;
        public Plugin? LoadedPlugin => null;
        public Plugin LoadPlugin() => null!;
    }

    public class ApplicationPlugins
    {
        public PluginRecord? FindPlugin(string pluginId) => null;
    }
}
