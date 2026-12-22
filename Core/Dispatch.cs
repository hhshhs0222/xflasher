namespace Xflasher.Core;

/// <summary>核心层不认识 WPF：界面启动时把线程调度交给它，控制台自检时就地执行。</summary>
public static class Dispatch
{
    public static Action<Action> Handler { get; set; } = a => a();

    public static void Do(Action a)
    {
        try { Handler(a); }
        catch { a(); }
    }
}
