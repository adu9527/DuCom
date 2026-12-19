using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using DuCom.Services;

namespace DuCom;

internal sealed class AbSettingRow : ObservableObject
{
    private readonly AbSettingField? _field;
    private readonly bool _hidden;
    private string _saved;
    private string _value;
    private bool _active=true;
    public string Key {get;}
    public string Group {get;}
    public string Label => _field?.Label ?? Key;
    public string Kind {get;}
    public string DisplayValue => _hidden ? "••••••" : Value;
    public string Description => string.IsNullOrEmpty(_field?.Hint) ? Key : _field.Hint+"\n"+Key;
    public string Limits => Kind=="number" ? $"{_field!.Min} – {_field.Max}" : $"≤ {_field?.MaxBytes} B";
    public IReadOnlyList<AbSettingOption> Options => _field?.Options ?? [];
    public bool Dirty => _value!=_saved;
    public bool Invalid => Dirty && _field?.Accepts(_value)!=true;
    public bool Active {get=>_active; private set=>SetProperty(ref _active,value);}
    public bool Enabled {get=>Value=="True"; set=>Value=value?"True":"False";}
    public string Value
    {
        get=>_value;
        set
        {
            if (value==null || Kind=="readonly" || !SetProperty(ref _value,value)) return;
            OnPropertyChanged(nameof(Enabled)); OnPropertyChanged(nameof(Dirty)); OnPropertyChanged(nameof(Invalid));
        }
    }
    internal AbSettingRow(string key,string value,AbSettingField? field,string other)
    {
        Key=key; _field=field; _saved=_value=value;
        Group=string.IsNullOrEmpty(field?.Group) ? other : field.Group;
        _hidden=key.Contains("secret",StringComparison.OrdinalIgnoreCase) || key.Contains("password",StringComparison.OrdinalIgnoreCase) ||
            key.EndsWith("_key",StringComparison.OrdinalIgnoreCase) || key.Contains("token",StringComparison.OrdinalIgnoreCase) ||
            field?.Label.Contains("密钥",StringComparison.Ordinal)==true;
        Kind=!_hidden && field!=null && field.Accepts(value) ? field.Kind : "readonly";
    }
    internal void RefreshDependencies(IReadOnlyDictionary<string,AbSettingRow> rows)
    {
        bool Match(string? key,bool expected) => key==null || (rows.TryGetValue(key,out var row) && row.Value==(expected?"True":"False"));
        Active=_field==null || Kind=="readonly" || (Match(_field.GroupDependsOn,true) && Match(_field.DependsOn,_field.DependsOnValue));
    }
    internal void MarkSaved() { _saved=_value; OnPropertyChanged(nameof(Dirty)); }
}

internal partial class AbSettingWindow : Window
{
    private readonly AbSettingSelection? _selection;
    private readonly string[] _files;
    private readonly IReadOnlyDictionary<string,AbSettingField> _schema;
    private Dictionary<string,AbSettingRow> _rows=new(StringComparer.OrdinalIgnoreCase);
    private AbSettingDocument? _document;
    private int _editing=-1, _download=-1;
    private bool _updating=true;
    internal bool Changed {get;private set;}
    private string TextFor(string key,params object[] values)=>string.Format(CultureInfo.CurrentCulture,(string)FindResource("Ab.Config"+key),values);

    internal AbSettingWindow(AbSettingSelection? selection,string? standalone)
    {
        InitializeComponent();
        _selection=selection;
        var bin=selection?.Bin ?? Path.GetDirectoryName(Path.GetDirectoryName(standalone!)!)!;
        _files=selection!=null ? AbSettingSelection.Files(bin) : [standalone!];
        if (_files.Length==0) throw new InvalidDataException("SETTING_MISSING");
        _schema=AbSettingSchema.Load(Path.Combine(bin,"xcfg.xm"));
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        ProjectTitle.Text=selection==null ? Title : TextFor("Project",Directory.GetParent(bin)!.Parent!.Name.ToUpperInvariant());
        var names=_files.Select(Path.GetFileName).ToArray();
        EditChoice.ItemsSource=names;
        if (selection==null) DownloadPanel.Visibility=Visibility.Collapsed;
        else
        {
            DownloadChoice.ItemsSource=names;
            _download=Array.IndexOf(_files,selection.Selected(_files));
            DownloadChoice.SelectedIndex=_download;
        }
        EditChoice.SelectedIndex=Math.Max(0,_download);
        _updating=false;
        LoadFile(EditChoice.SelectedIndex);
    }

    private void LoadFile(int index)
    {
        _updating=true;
        try
        {
            _editing=index;
            _document=null;
            _rows.Clear();
            Fields.ItemsSource=null; Groups.ItemsSource=null; Search.Clear();
            SectionTitle.Text=CountLabel.Text="";
            Location.Text=_selection==null ? _files[index] : Path.Combine("Output","bin","Settings",Path.GetFileName(_files[index]));
            Location.ToolTip=_files[index];
            _document=AbSettingDocument.Load(_files[index]);
            var other=TextFor("Other");
            foreach (var (key,value) in _document.Values)
            {
                var row=new AbSettingRow(key,value,_schema.GetValueOrDefault(key),other);
                row.PropertyChanged+=RowChanged;
                _rows.Add(key,row);
            }
            foreach (var row in _rows.Values) row.RefreshDependencies(_rows);
            Groups.ItemsSource=_rows.Values.Select(r=>r.Group).Distinct().OrderBy(g=>g==other).ToArray();
            Groups.SelectedIndex=0;
            Filter();
            UpdateStatus();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SaveButton.IsEnabled=false;
            Message(TextFor("ReadError")+" · "+AbTrace.Reason(ex),"Danger");
        }
        finally {_updating=false;}
    }
    private void RowChanged(object? sender,PropertyChangedEventArgs e)
    {
        if (_updating || e.PropertyName!=nameof(AbSettingRow.Value)) return;
        if (sender is AbSettingRow {Kind:"bool"}) foreach (var row in _rows.Values) row.RefreshDependencies(_rows);
        UpdateStatus();
    }
    private void GroupChanged(object sender,SelectionChangedEventArgs e)
    {
        if (_updating) return;
        if (Search.Text.Length>0) Search.Clear(); else Filter();
    }
    private void SearchChanged(object sender,TextChangedEventArgs e) {if (!_updating) Filter();}
    private void Filter()
    {
        var term=Search.Text.Trim();
        var group=Groups.SelectedItem as string;
        var matches=_rows.Values.Where(row=>term.Length==0 ? row.Group==group :
            row.Key.Contains(term,StringComparison.OrdinalIgnoreCase) || row.Label.Contains(term,StringComparison.OrdinalIgnoreCase)).ToArray();
        Fields.ItemsSource=matches;
        SectionTitle.Text=term.Length==0 ? group : TextFor("Results");
        CountLabel.Text=TextFor("Count",matches.Length);
        Scroller.ScrollToTop();
    }
    private void Message(string message,string brush="TextSecondary",string? detail=null)
    {
        Status.Text=message; Status.ToolTip=detail;
        Status.SetResourceReference(TextBlock.ForegroundProperty,"Brush."+brush);
    }
    private void UpdateStatus()
    {
        var invalid=_rows.Values.FirstOrDefault(r=>r.Invalid);
        var count=_rows.Values.Count(r=>r.Dirty);
        SaveButton.IsEnabled=_document!=null && invalid==null && count>0;
        if (invalid!=null) Message(TextFor("Invalid",invalid.Label,invalid.Limits),"Danger");
        else if (count>0) Message(TextFor("Modified",count,Path.GetFileName(_files[_editing])),"Accent");
        else if (_selection!=null && _download<0) Message(TextFor("Pick"),"Warning");
        else if (_schema.Count==0) Message(TextFor("NoSchema"),"Warning");
        else Message(TextFor(_download>=0 && _download!=_editing ? "Independent" : "Hint"));
    }
    private void DownloadChanged(object sender,SelectionChangedEventArgs e)
    {
        if (_updating || _selection==null || DownloadChoice.SelectedIndex==_download) return;
        try
        {
            var index=DownloadChoice.SelectedIndex;
            if (index<0) throw new InvalidDataException("SETTING_MISSING");
            _=AbSettingDocument.Load(_files[index]);
            _selection.Select(_files[index]);
            _download=index; Changed=true;
            Message(TextFor("Selected",Path.GetFileName(_files[index])),"Success");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            DownloadChoice.SelectedIndex=_download;
            Message(TextFor("SelectError")+" · "+AbTrace.Reason(ex),"Danger");
        }
    }
    private bool CanDiscard()=>!_rows.Values.Any(r=>r.Dirty) ||
        ThemedMessageDialog.Confirm(this,TextFor("Discard",Path.GetFileName(_files[_editing])),Title,"Ab.ConfigDiscardButton","Ab.Cancel");
    private void EditChanged(object sender,SelectionChangedEventArgs e)
    {
        if (_updating || EditChoice.SelectedIndex==_editing) return;
        if (EditChoice.SelectedIndex<0 || !CanDiscard()) {EditChoice.SelectedIndex=_editing;return;}
        LoadFile(EditChoice.SelectedIndex);
    }
    private void Save(object sender,RoutedEventArgs e)
    {
        if (_document==null || !SaveButton.IsEnabled || _rows.Values.Any(r=>r.Invalid)) return;
        try
        {
            var changes=_rows.Values.Where(r=>r.Dirty).ToDictionary(r=>r.Key,r=>r.Value);
            var backup=_document.Save(changes);
            foreach (var row in _rows.Values) row.MarkSaved();
            Changed=true;
            SaveButton.IsEnabled=false;
            Message(TextFor("Saved",Path.GetFileName(_files[_editing]),changes.Count),"Success",backup);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Message(TextFor(ex.Message=="SETTING_CHANGED" ? "Conflict" : "SaveError")+" · "+AbTrace.Reason(ex),"Danger");
        }
    }
    private void CloseEditor(object sender,RoutedEventArgs e)=>Close();
    private void OnClosing(object? sender,CancelEventArgs e) {if (!CanDiscard()) e.Cancel=true;}
}
