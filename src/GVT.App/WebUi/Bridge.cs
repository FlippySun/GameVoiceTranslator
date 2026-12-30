using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using GVT.Core.Config;
using GVT.Core.Pipeline;

namespace GVT.App.WebUi;

/// <summary>标上它的属性不发给网页（网页用不到，或内容太大）。</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class WebIgnoreAttribute : Attribute;

/// <summary>
/// 把 ViewModel 原样“镜像”给网页界面，并把网页的操作送回来。
///
/// 会通知变化的对象（ViewModel、对话卡片、列表）各有一个编号，网页按编号保存一份；属性变了只发变了的那几个。
/// 普通的记录对象直接嵌在所属属性里。网页能做的只有三件事：改一个属性、执行一个命令、调用一个登记过的动作。
/// 必须在 UI 线程使用。
/// </summary>
public sealed class Bridge
{
    private const string Host = "GVT";

    /// <summary>每个发给网页的对象的记录。</summary>
    private sealed class Node
    {
        public required int Id { get; init; }
        public bool Listening;
        /// <summary>网页已经有这个对象（页面重新加载后作废）。</summary>
        public int Generation = -1;
        public readonly Dictionary<string, string> Sent = new(StringComparer.Ordinal);
        /// <summary>这个列表挂在哪个对象上：列表变了，那个对象上算出来的属性也要重新看一遍。</summary>
        public WeakReference<object>? Owner;
    }

    private readonly Action<string> _post;
    private readonly ConditionalWeakTable<object, Node> _nodes = new();
    private readonly Dictionary<int, WeakReference<object>> _byId = new();
    private readonly Dictionary<object, bool> _dirty = new(ReferenceEqualityComparer.Instance);
    private readonly Queue<object> _fresh = new();
    private readonly Dictionary<string, object> _roots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<JsonElement, object?>> _actions = new(StringComparer.Ordinal);
    private readonly Dictionary<Type, PropertyInfo[]> _properties = new();
    private readonly HashSet<ICommand> _commands = new(ReferenceEqualityComparer.Instance);
    private readonly ConditionalWeakTable<ICommand, object> _commandOwner = new();
    private readonly DispatcherTimer _flush;
    private int _nextId = 1, _generation, _pruneAt = 4000;

    /// <summary>网页加载好、拿到第一份完整状态之后。</summary>
    public event Action? Ready;
    public bool Connected { get; private set; }

    private bool _paused;
    /// <summary>窗口收进托盘时暂停推送，变化先记着，打开时一起发。</summary>
    public bool Paused
    {
        get => _paused;
        set { _paused = value; if (!value) Flush(); }
    }

    public Bridge(Action<string> post, Dispatcher dispatcher)
    {
        _post = post;
        _flush = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(30) };
        _flush.Tick += (_, _) => Flush();
    }

    public void AddRoot(string name, object viewModel) => _roots[name] = viewModel;

    /// <summary>网页可以调用的动作（窗口按钮、拖动、保存 Key 这类不是“改属性/执行命令”的事）。</summary>
    public void On(string name, Func<JsonElement, object?> action) => _actions[name] = action;
    public void On(string name, Action<JsonElement> action) => _actions[name] = a => { action(a); return null; };

    /// <summary>发一条不经过状态同步的消息（电平表、一次性的界面动作）。</summary>
    public void Send(string type, object? data = null)
    {
        if (!Connected || _paused) return;
        // 先把攒着的状态发出去，网页处理这条消息时看到的就是最新的
        if (_dirty.Count > 0 && type != "levels") Flush();
        _post(JsonSerializer.Serialize(new { t = type, data }));
    }

    /// <summary>网页传回来的 {"$ref": 编号} 指的是哪个对象。</summary>
    public T? Find<T>(JsonElement value) where T : class
        => value.ValueKind == JsonValueKind.Object && value.TryGetProperty("$ref", out var r) ? Find(r.GetInt32()) as T : null;

    /// <summary>某个对象在网页里的编号。</summary>
    public int IdOf(object o) => Track(o).Id;

    // =====================================================================
    // 网页 → 程序
    // =====================================================================

    public void Receive(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var m = doc.RootElement;
            switch (m.GetProperty("t").GetString())
            {
                case "ready": SendAll(); break;
                case "set": Set(m.GetProperty("id").GetInt32(), m.GetProperty("prop").GetString()!, m.GetProperty("value")); break;
                case "cmd": Execute(m.GetProperty("id").GetInt32(), m.GetProperty("name").GetString()!, m.TryGetProperty("arg", out var a) ? a : default); break;
                case "act":
                    if (_actions.TryGetValue(m.GetProperty("name").GetString()!, out var action))
                    {
                        var result = action(m.TryGetProperty("arg", out var arg) ? arg : default);
                        if (m.TryGetProperty("rid", out var rid)) _post(JsonSerializer.Serialize(new { t = "reply", rid = rid.GetInt32(), data = result }));
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"界面操作出错：{(ex as TargetInvocationException)?.InnerException ?? ex}");
        }
    }

    private void Set(int id, string prop, JsonElement value)
    {
        if (Find(id) is not { } target) return;
        var p = PropertiesOf(target.GetType()).FirstOrDefault(x => x.Name == prop);
        if (p?.SetMethod is not { IsPublic: true }) return;
        var converted = FromJson(value, p.PropertyType, out bool ok);
        // 不管接不接受，都把真实的值再发一次：网页上的控件以程序为准
        if (_nodes.TryGetValue(target, out var node)) node.Sent.Remove(prop);
        MarkDirty(target);
        if (ok) p.SetValue(target, converted);
    }

    private void Execute(int id, string name, JsonElement arg)
    {
        if (Find(id) is not { } target) return;
        if (PropertiesOf(target.GetType()).FirstOrDefault(x => x.Name == name)?.GetValue(target) is not ICommand command) return;
        object? parameter = null;
        var type = command.GetType();
        if (arg.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            var wanted = type.IsGenericType ? type.GetGenericArguments()[0] : typeof(object);
            parameter = FromJson(arg, wanted, out bool ok);
            if (!ok) return;
        }
        else if (type.IsGenericType && type.GetGenericArguments()[0].IsValueType) return;
        if (command.CanExecute(parameter)) command.Execute(parameter);
    }

    private object? FromJson(JsonElement v, Type type, out bool ok)
    {
        ok = true;
        var t = Nullable.GetUnderlyingType(type) ?? type;
        switch (v.ValueKind)
        {
            case JsonValueKind.Null or JsonValueKind.Undefined:
                ok = !type.IsValueType || Nullable.GetUnderlyingType(type) != null;
                return null;
            case JsonValueKind.Object when v.TryGetProperty("$ref", out var r):
                var found = Find(r.GetInt32());
                ok = found != null && type.IsInstanceOfType(found);
                return ok ? found : null;
            case JsonValueKind.True or JsonValueKind.False:
                ok = t == typeof(bool) || t == typeof(object);
                return v.GetBoolean();
            case JsonValueKind.Number:
                if (t == typeof(int)) return (int)Math.Round(v.GetDouble());
                if (t == typeof(double) || t == typeof(object)) return v.GetDouble();
                if (t == typeof(float)) return (float)v.GetDouble();
                if (t == typeof(long)) return (long)v.GetDouble();
                if (t.IsEnum) return Enum.ToObject(t, v.GetInt32());
                break;
            case JsonValueKind.String:
                var s = v.GetString()!;
                if (t == typeof(string) || t == typeof(object)) return s;
                if (t.IsEnum && Enum.TryParse(t, s, out var e)) return e;
                if (t == typeof(int) && int.TryParse(s, out var i)) return i;
                if (t == typeof(double) && double.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out var d)) return d;
                break;
        }
        ok = false;
        return null;
    }

    private object? Find(int id) => _byId.TryGetValue(id, out var w) && w.TryGetTarget(out var o) ? o : null;

    // =====================================================================
    // 程序 → 网页
    // =====================================================================

    private void SendAll()
    {
        _generation++;
        Connected = true;
        _dirty.Clear();
        _fresh.Clear();
        var roots = new Dictionary<string, int>();
        foreach (var (name, vm) in _roots)
        {
            var node = Track(vm);
            Enqueue(vm, node);
            roots[name] = node.Id;
        }
        Emit("init", roots);
        Ready?.Invoke();
    }

    private void Flush()
    {
        _flush.Stop();
        if (_paused) return;
        if (Connected) Emit("sync", null);
        else _dirty.Clear();
    }

    private void Emit(string type, Dictionary<string, int>? roots)
    {
        using var buffer = new MemoryStream();
        int count = 0;
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("t", type);
            if (roots != null)
            {
                w.WritePropertyName("roots");
                w.WriteRawValue(JsonSerializer.Serialize(roots));
            }
            w.WriteStartArray("objs");
            var changed = _dirty.Keys.ToList();
            _dirty.Clear();
            foreach (var o in changed)
                if (_nodes.TryGetValue(o, out var node) && node.Generation == _generation) count += WriteObject(w, o, node, full: false);
            while (_fresh.Count > 0)
            {
                var o = _fresh.Dequeue();
                if (_nodes.TryGetValue(o, out var node)) count += WriteObject(w, o, node, full: true);
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        if (count > 0 || roots != null) _post(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
        Prune();
    }

    /// <summary>写一个有编号的对象。full = 网页还没有它；否则只写和上次不一样的属性。</summary>
    private int WriteObject(Utf8JsonWriter w, object o, Node node, bool full)
    {
        if (o is IEnumerable list and INotifyCollectionChanged)
        {
            var json = ToJson(Json => WriteArray(Json, list, o, 0));
            if (!full && node.Sent.TryGetValue("$list", out var old) && old == json) return 0;
            node.Sent["$list"] = json;
            w.WriteStartObject();
            w.WriteNumber("id", node.Id);
            w.WritePropertyName("list");
            w.WriteRawValue(json);
            w.WriteEndObject();
            return 1;
        }

        List<(string Name, string Json)>? changes = null;
        foreach (var p in PropertiesOf(o.GetType()))
        {
            object? value;
            try { value = p.GetValue(o); }
            catch (Exception ex) { Log.Warn($"界面读取 {o.GetType().Name}.{p.Name} 出错：{ex.GetBaseException().Message}"); continue; }
            var json = ToJson(x => WriteValue(x, value, o, 0));
            if (!full && node.Sent.TryGetValue(p.Name, out var old) && old == json) continue;
            node.Sent[p.Name] = json;
            (changes ??= new()).Add((p.Name, json));
        }
        if (changes == null) return 0;
        w.WriteStartObject();
        w.WriteNumber("id", node.Id);
        w.WriteStartObject("props");
        foreach (var (name, json) in changes)
        {
            w.WritePropertyName(name);
            w.WriteRawValue(json);
        }
        w.WriteEndObject();
        w.WriteEndObject();
        return 1;
    }

    private static string ToJson(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer)) write(w);
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private void WriteArray(Utf8JsonWriter w, IEnumerable list, object owner, int depth)
    {
        w.WriteStartArray();
        foreach (var item in list) WriteValue(w, item, owner, depth + 1);
        w.WriteEndArray();
    }

    private void WriteValue(Utf8JsonWriter w, object? value, object owner, int depth)
    {
        switch (value)
        {
            case null: w.WriteNullValue(); return;
            case string s: w.WriteStringValue(s); return;
            case bool b: w.WriteBooleanValue(b); return;
            case int i: w.WriteNumberValue(i); return;
            case long l: w.WriteNumberValue(l); return;
            case double d: if (double.IsFinite(d)) w.WriteNumberValue(d); else w.WriteNullValue(); return;
            case float f: if (float.IsFinite(f)) w.WriteNumberValue(f); else w.WriteNullValue(); return;
            case Enum e: w.WriteStringValue(e.ToString()); return;
            case DateTime t: w.WriteStringValue(t); return;
            case SolidColorBrush brush: w.WriteStringValue(Css(brush.Color)); return;
            case Color color: w.WriteStringValue(Css(color)); return;
            case XmlLanguage language: w.WriteStringValue(language.IetfLanguageTag); return;
            case ICommand command:
                if (_commands.Add(command))
                {
                    _commandOwner.AddOrUpdate(command, owner);
                    command.CanExecuteChanged += OnCanExecuteChanged;
                }
                w.WriteStartObject();
                w.WriteBoolean("$cmd", command is not IRelayCommand || !command.GetType().IsGenericType ? command.CanExecute(null) : true);
                w.WriteEndObject();
                return;
        }
        if (depth > 6 || value is float[] or byte[] or Delegate or DependencyObject or Stream or Brush) { w.WriteNullValue(); return; }

        if (value is INotifyPropertyChanged or INotifyCollectionChanged)
        {
            var node = Track(value);
            if (value is INotifyCollectionChanged) node.Owner = new WeakReference<object>(owner);
            if (node.Generation != _generation) Enqueue(value, node);
            w.WriteStartObject();
            w.WriteNumber("$", node.Id);
            w.WriteEndObject();
            return;
        }
        if (value is IDictionary dictionary)
        {
            w.WriteStartObject();
            foreach (DictionaryEntry kv in dictionary)
            {
                w.WritePropertyName(kv.Key.ToString() ?? "");
                WriteValue(w, kv.Value, owner, depth + 1);
            }
            w.WriteEndObject();
            return;
        }
        if (value is IEnumerable list) { WriteArray(w, list, owner, depth); return; }

        var type = value.GetType();
        if (type.Namespace?.StartsWith(Host, StringComparison.Ordinal) != true && !type.Name.StartsWith("<>")) { w.WriteNullValue(); return; }
        w.WriteStartObject();
        w.WriteNumber("$id", Track(value).Id);
        // 术语包里带着全部词条：网页只要名字和说明
        if (value is TermPack pack)
        {
            w.WriteString("Id", pack.Id);
            w.WriteString("Name", pack.ToString());
        }
        else
        {
            foreach (var p in PropertiesOf(type))
            {
                object? v;
                try { v = p.GetValue(value); }
                catch { continue; }
                w.WritePropertyName(p.Name);
                WriteValue(w, v, value, depth + 1);
            }
        }
        w.WriteEndObject();
    }

    private static string Css(Color c) => c.A == 255 ? $"#{c.R:x2}{c.G:x2}{c.B:x2}" : $"#{c.R:x2}{c.G:x2}{c.B:x2}{c.A:x2}";

    private PropertyInfo[] PropertiesOf(Type type)
    {
        if (_properties.TryGetValue(type, out var cached)) return cached;
        return _properties[type] = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract"
                && p.GetCustomAttribute<WebIgnoreAttribute>() == null && !typeof(Delegate).IsAssignableFrom(p.PropertyType))
            .DistinctBy(p => p.Name)
            .ToArray();
    }

    // =====================================================================
    // 跟踪变化
    // =====================================================================

    private Node Track(object o)
    {
        var node = _nodes.GetValue(o, _ => new Node { Id = _nextId++ });
        _byId.TryAdd(node.Id, new WeakReference<object>(o));
        if (!node.Listening)
        {
            node.Listening = true;
            if (o is INotifyPropertyChanged p) p.PropertyChanged += OnPropertyChanged;
            if (o is INotifyCollectionChanged c) c.CollectionChanged += OnCollectionChanged;
        }
        return node;
    }

    private void Enqueue(object o, Node node)
    {
        node.Generation = _generation;
        node.Sent.Clear();
        _fresh.Enqueue(o);
    }

    private void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender != null) MarkDirty(sender);
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (sender == null) return;
        MarkDirty(sender);
        if (_nodes.TryGetValue(sender, out var node) && node.Owner != null && node.Owner.TryGetTarget(out var owner) && _nodes.TryGetValue(owner, out _)) MarkDirty(owner);
    }

    private void OnCanExecuteChanged(object? sender, EventArgs e)
    {
        if (sender is ICommand c && _commandOwner.TryGetValue(c, out var owner)) MarkDirty(owner);
    }

    private void MarkDirty(object o)
    {
        // 引擎线程来的通知转回界面线程
        if (!_flush.Dispatcher.CheckAccess()) { _flush.Dispatcher.BeginInvoke(() => MarkDirty(o)); return; }
        _dirty[o] = true;
        if (!_flush.IsEnabled) _flush.Start();
    }

    /// <summary>清掉已经回收的对象的记录。</summary>
    private void Prune()
    {
        if (_byId.Count < _pruneAt) return;
        foreach (var id in _byId.Where(kv => !kv.Value.TryGetTarget(out _)).Select(kv => kv.Key).ToList()) _byId.Remove(id);
        _pruneAt = Math.Max(4000, _byId.Count * 2);
    }
}
