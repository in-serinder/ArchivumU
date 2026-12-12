using ArchivumU_v2.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ArchivumU_v2.ViewModels;

/// <summary>分组（设备上的一个块）。</summary>
public sealed class BlockViewModel : ObservableObject
{
    private string _name = "";
    private int _count;
    private long _atime;

    public int Id { get; }

    /// <summary>最后修改时间（Unix 秒，0 = 未记录）。</summary>
    public long MTime { get; }

    public BlockViewModel(int id, string name, int count, long mtime = 0, long atime = 0)
    {
        Id = id;
        _name = name;
        _count = count;
        MTime = mtime;
        _atime = atime;
    }

    public string Name
    {
        get => _name;
        private set { if (SetProperty(ref _name, value)) OnPropertyChanged(nameof(Display)); }
    }

    public int Count
    {
        get => _count;
        private set { if (SetProperty(ref _count, value)) OnPropertyChanged(nameof(CountText)); }
    }

    public string CountText => _count.ToString();
    public string IdText => "#" + Id;
    public string Display => Name;

    /// <summary>上次打开时间（设备在 BLOCK_OPEN 里返回的旧值）。</summary>
    public string LastOpenText => _atime > 0 ? BinaryApi.TimeText(_atime) : "从未打开";
    public bool HasLastOpen => _atime > 0;

    public string MTimeText => BinaryApi.TimeText(MTime);
    public bool HasMTime => MTime > 0;

    /// <summary>BLOCK_OPEN 返回后由 ViewModel 回填。</summary>
    public void SetLastOpen(long unixSeconds)
    {
        if (_atime == unixSeconds) return;
        _atime = unixSeconds;
        OnPropertyChanged(nameof(LastOpenText));
        OnPropertyChanged(nameof(HasLastOpen));
    }
}
