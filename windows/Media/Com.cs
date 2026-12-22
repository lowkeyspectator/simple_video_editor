using Windows.Win32;
using Windows.Win32.System.Com;

namespace SimpleVideoEditor.Media;

/// <summary>Keeps one reference to a Windows object, and lets go of it when disposed.</summary>
internal sealed unsafe class Com<T>(T* pointer) : IDisposable where T : unmanaged
{
    public T* Ptr { get; private set; } = pointer;
    public IUnknown* Unknown => (IUnknown*)Ptr;

    public static implicit operator T*(Com<T> com) => com.Ptr;

    /// <summary>Another side of the same object, or null when it doesn't have that one.</summary>
    public Com<TOther>? As<TOther>() where TOther : unmanaged, IComIID
    {
        var id = TOther.Guid;
        void* other = null;
        return Unknown->QueryInterface(&id, &other).Succeeded ? new((TOther*)other) : null;
    }

    public void Dispose()
    {
        if (Ptr is not null) Unknown->Release();
        Ptr = null;
    }
}
