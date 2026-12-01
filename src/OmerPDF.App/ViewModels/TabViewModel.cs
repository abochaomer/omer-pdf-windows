using System.IO;
using OmerPDF.App.Services;

namespace OmerPDF.App.ViewModels;

/// <summary>Base for the items in the browser-style tab strip.</summary>
public abstract class TabViewModel : ViewModelBase
{
    private string _title = "";
    public string Title { get => _title; set => Set(ref _title, value); }
    public virtual string ToolTip => Title;
    public abstract bool IsHome { get; }
    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    public virtual bool IsModified => false;
    public virtual string Icon => IsHome ? "" : "";
    public void RaiseTitle() { OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(IsModified)); OnPropertyChanged(nameof(ToolTip)); }
}

public sealed class HomeTabViewModel : TabViewModel
{
    public HomeTabViewModel() { Title = Loc.T("Tab_Home"); Loc.LanguageChanged += (_, _) => Title = Loc.T("Tab_Home"); }
    public override bool IsHome => true;
}

/// <summary>Tab for one open document. The heavy state lives in <see cref="DocumentSession"/>.</summary>
public sealed class DocumentTabViewModel : TabViewModel
{
    public DocumentSession Session { get; }
    public DocumentTabViewModel(DocumentSession session)
    {
        Session = session;
        Title = Path.GetFileName(session.FilePath);
        session.Changed += (_, _) => { Title = Path.GetFileName(Session.FilePath); RaiseTitle(); };
    }
    public override bool IsHome => false;
    public override bool IsModified => Session.IsModified;
    public override string ToolTip => Session.FilePath;
}
