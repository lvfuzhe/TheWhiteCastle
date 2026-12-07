using System;
using UnityEngine.UI;

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System.Collections;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.EventSystems;
#endif

internal sealed class WindowsTouchKeyboard
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    : MonoBehaviour, ISelectHandler, IPointerClickHandler, IDeselectHandler
#endif
{
    internal static void Attach(Selectable field, Func<bool> isEditing)
    {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        if (!Application.isBatchMode)
        {
            var keyboard = field.gameObject.AddComponent<WindowsTouchKeyboard>();
            keyboard.field = field;
            keyboard.isEditing = isEditing;
        }
#endif
    }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    private static WindowsTouchKeyboard owner;
    private static IntPtr keyboardWindow;
    private Selectable field;
    private Func<bool> isEditing;
    private bool showRequested;
    private bool touchRequested;

    public void OnSelect(BaseEventData data) => Request(data as PointerEventData);
    public void OnPointerClick(PointerEventData data) => Request(data);
    public void OnDeselect(BaseEventData data) => QueueDismiss();
    private void OnDisable() => QueueDismiss();

    private void Request(PointerEventData pointer)
    {
        if (pointer != null && pointer.button != PointerEventData.InputButton.Left) return;
        showRequested = true;
        touchRequested |= pointer != null && pointer.pointerId >= 0;
    }

    private void LateUpdate()
    {
        if (showRequested && field.IsInteractable() && isEditing())
        {
            showRequested = false;
            var fromTouch = touchRequested;
            touchRequested = false;
            var window = GetAncestor(GetActiveWindow(), 2); // GA_ROOT
            var always = ShowOnEverySelection();
            if (window != IntPtr.Zero && (fromTouch || always) && Show(window, always))
            {
                owner = this;
                keyboardWindow = window;
            }
        }

        if (owner == this && !isEditing()) QueueDismiss();
    }

    private void QueueDismiss()
    {
        showRequested = false;
        touchRequested = false;
        if (owner != this) return;
        owner = null;
        var events = EventSystem.current;
        if (events != null && events.isActiveAndEnabled)
            events.StartCoroutine(DismissAfterSelection(events));
    }

    private static IEnumerator DismissAfterSelection(EventSystem events)
    {
        yield return null;
        if (owner != null || keyboardWindow == IntPtr.Zero) yield break;
        var selected = events.currentSelectedGameObject;
        if (selected != null && selected.TryGetComponent<WindowsTouchKeyboard>(out var next) && next.isEditing())
        {
            owner = next;
            yield break;
        }

        var window = keyboardWindow;
        keyboardWindow = IntPtr.Zero;
        if (GetForegroundWindow() == window) TrySetInputPane(window, false);
    }

    private static bool ShowOnEverySelection()
    {
        const string key = @"Software\Microsoft\TabletTip\1.7";
        var currentUser = new IntPtr(unchecked((int)0x80000001)); // HKEY_CURRENT_USER
        uint size = sizeof(uint);
        const uint dwordOnly = 0x10; // RRF_RT_REG_DWORD
        return RegGetValueW(currentUser, key, "TouchKeyboardTapInvoke", dwordOnly,
            IntPtr.Zero, out var mode, ref size) == 0 && mode == 2;
    }

    private static bool Show(IntPtr window, bool always)
    {
        if (TrySetInputPane(window, true)) return true;
        // TryShow can decline when a hardware keyboard is connected. Honor the
        // explicit Always preference by invoking the same tablet input panel.
        return always && TryShowTabletTip();
    }

    private static bool TrySetInputPane(IntPtr window, bool show)
    {
        const string runtimeClass = "Windows.UI.ViewManagement.InputPane";
        const int changedApartment = unchecked((int)0x80010106);
        var initialized = RoInitialize(0); // RO_INIT_SINGLETHREADED
        if (initialized < 0 && initialized != changedApartment) return false;

        IntPtr name = IntPtr.Zero, factory = IntPtr.Zero, pane = IntPtr.Zero;
        try
        {
            if (WindowsCreateString(runtimeClass, runtimeClass.Length, out name) < 0) return false;
            var interopId = new Guid("75CF2C57-9195-4931-8332-F0B409E916AF");
            if (RoGetActivationFactory(name, ref interopId, out factory) < 0) return false;
            var paneId = new Guid("8A6B3F26-7090-4793-944C-C3F2CDE26276");
            // Both WinRT interfaces extend IInspectable, which occupies slots 0 through 5.
            var getForWindow = Method<GetInputPaneForWindow>(factory, 6);
            if (getForWindow(factory, window, ref paneId, out pane) < 0) return false;
            return Method<SetInputPaneVisibility>(pane, show ? 6 : 7)(pane, out var result) >= 0 && result != 0;
        }
        finally
        {
            if (pane != IntPtr.Zero) Marshal.Release(pane);
            if (factory != IntPtr.Zero) Marshal.Release(factory);
            if (name != IntPtr.Zero) WindowsDeleteString(name);
            if (initialized >= 0) RoUninitialize();
        }
    }

    private static bool TryShowTabletTip()
    {
        object frameworkPane = null, invocation = null;
        try
        {
            var paneClass = Type.GetTypeFromCLSID(new Guid("D5120AA3-46BA-44C5-822D-CA8092C1FC72"));
            frameworkPane = Activator.CreateInstance(paneClass);
            var location = ((IFrameworkInputPane)frameworkPane).Location(out var bounds);
            if (location < 0) return false;
            if (bounds.Bottom > bounds.Top && bounds.Right > bounds.Left) return true;

            var tipClass = Type.GetTypeFromCLSID(new Guid("4CE576FA-83DC-4F88-951C-9D0782B4E376"));
            invocation = Activator.CreateInstance(tipClass);
            return ((ITipInvocation)invocation).Toggle(GetDesktopWindow()) >= 0;
        }
        catch (COMException)
        {
            return false;
        }
        finally
        {
            if (invocation != null) Marshal.ReleaseComObject(invocation);
            if (frameworkPane != null) Marshal.ReleaseComObject(frameworkPane);
        }
    }

    private static T Method<T>(IntPtr instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetInputPaneForWindow(IntPtr factory, IntPtr window, ref Guid interfaceId, out IntPtr pane);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetInputPaneVisibility(IntPtr pane, out byte result);

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenRect
    {
        internal int Left, Top, Right, Bottom;
    }

    [ComImport, Guid("5752238B-24F0-495A-82F1-2FD593056796"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFrameworkInputPane
    {
        [PreserveSig] int Advise(IntPtr window, IntPtr handler, out uint cookie);
        [PreserveSig] int AdviseWithHWND(IntPtr window, IntPtr handler, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int Location(out ScreenRect bounds);
    }

    [ComImport, Guid("37C994E7-432B-4834-A2F7-DCE1F13B834B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITipInvocation
    {
        [PreserveSig] int Toggle(IntPtr window);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegGetValueW(IntPtr key, string subkey, string name, uint flags,
        IntPtr valueType, out uint value, ref uint size);
    [DllImport("combase.dll")] private static extern int RoInitialize(uint mode);
    [DllImport("combase.dll")] private static extern void RoUninitialize();
    [DllImport("combase.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int WindowsCreateString(string source, int length, out IntPtr value);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr value);
    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr name, ref Guid interfaceId, out IntPtr factory);
#endif
}
