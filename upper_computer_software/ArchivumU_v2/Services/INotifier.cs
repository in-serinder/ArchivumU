namespace ArchivumU_v2.Services;

/// <summary>界面通知抽象 —— 让 ViewModel 不直接依赖具体弹窗实现。</summary>
public interface INotifier
{
    void Notify(string title, string message, bool success = true);
}

/// <summary>无界面时的空实现（单元测试 / 控制台自检用）。</summary>
public sealed class NullNotifier : INotifier
{
    public void Notify(string title, string message, bool success = true) { }
}
