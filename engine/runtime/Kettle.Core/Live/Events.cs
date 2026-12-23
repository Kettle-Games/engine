namespace Kettle;

public delegate void UnityAction();
public delegate void UnityAction<T0>(T0 arg0);
public delegate void UnityAction<T0, T1>(T0 arg0, T1 arg1);
public delegate void UnityAction<T0, T1, T2>(T0 arg0, T1 arg1, T2 arg2);

/// <summary>Listeners added in code, called in the order added (Unity's UnityEvent; listeners set up in the inspector
/// aren't brought over). Invoke allocates nothing; a listener added or removed during it waits for the next. A listener
/// that throws is logged (its behaviour switched off) and the others still run.</summary>
public class UnityEvent
{
    readonly List<UnityAction> calls = new();
    UnityAction[] running = [];
    bool changed = true;
    public void AddListener(UnityAction call) { calls.Add(call); changed = true; }
    public void RemoveListener(UnityAction call) { calls.Remove(call); changed = true; }
    public void RemoveAllListeners() { calls.Clear(); changed = true; }
    public int GetPersistentEventCount() => 0;
    public void Invoke()
    {
        if (changed) { running = calls.ToArray(); changed = false; }
        foreach (var c in running) try { System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack(); c(); } catch (Exception e) { Runtime.CallbackThrew(c.Target, "a UnityEvent listener", e); }
    }
}

/// <summary>Unity's UnityEvent with one argument.</summary>
public class UnityEvent<T0>
{
    readonly List<UnityAction<T0>> calls = new();
    UnityAction<T0>[] running = [];
    bool changed = true;
    public void AddListener(UnityAction<T0> call) { calls.Add(call); changed = true; }
    public void RemoveListener(UnityAction<T0> call) { calls.Remove(call); changed = true; }
    public void RemoveAllListeners() { calls.Clear(); changed = true; }
    public int GetPersistentEventCount() => 0;
    public void Invoke(T0 arg0)
    {
        if (changed) { running = calls.ToArray(); changed = false; }
        foreach (var c in running) try { System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack(); c(arg0); } catch (Exception e) { Runtime.CallbackThrew(c.Target, "a UnityEvent listener", e); }
    }
}

/// <summary>Unity's UnityEvent with two arguments.</summary>
public class UnityEvent<T0, T1>
{
    readonly List<UnityAction<T0, T1>> calls = new();
    UnityAction<T0, T1>[] running = [];
    bool changed = true;
    public void AddListener(UnityAction<T0, T1> call) { calls.Add(call); changed = true; }
    public void RemoveListener(UnityAction<T0, T1> call) { calls.Remove(call); changed = true; }
    public void RemoveAllListeners() { calls.Clear(); changed = true; }
    public void Invoke(T0 arg0, T1 arg1)
    {
        if (changed) { running = calls.ToArray(); changed = false; }
        foreach (var c in running) try { System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack(); c(arg0, arg1); } catch (Exception e) { Runtime.CallbackThrew(c.Target, "a UnityEvent listener", e); }
    }
}
