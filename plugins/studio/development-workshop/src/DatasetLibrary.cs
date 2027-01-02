using System.Runtime.InteropServices;
using System.Text.Json;

namespace AccessRelay.DevelopmentWorkshop;

/// <summary>Calls the dataset code in runtime/ar_dataset.dll. Its source is in native/.</summary>
internal sealed class DatasetLibrary(string packageDirectory) : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint CallFunction(byte[] request, nuint length, out nuint replyLength);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeFunction(nint reply, nuint length);

    private readonly object _gate = new();
    private nint _module;
    private CallFunction? _call;
    private FreeFunction? _free;
    private bool _disposed;

    internal JsonElement Call(string marketplaceRoot, string op, JsonElement payload)
    {
        byte[] request = JsonSerializer.SerializeToUtf8Bytes(new { marketplaceRoot, op, payload });
        byte[] reply;
        // One call at a time. Two saves must not both read labels.json before either writes it.
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_module == 0) Load();
            nint data = _call!(request, (nuint)request.Length, out nuint length);
            try
            {
                reply = new byte[checked((int)length)];
                Marshal.Copy(data, reply, 0, reply.Length);
            }
            finally { _free!(data, length); }
        }
        using var document = JsonDocument.Parse(reply);
        var root = document.RootElement;
        if (!root.GetProperty("ok").GetBoolean())
            throw new InvalidOperationException(root.GetProperty("message").GetString());
        return root.GetProperty("value").Clone();
    }

    private void Load()
    {
        string path = Path.Combine(packageDirectory, "runtime", "ar_dataset.dll");
        if (!File.Exists(path))
            throw new FileNotFoundException("The dataset tool is missing from this add-on. Reinstall Development Workshop in the Marketplace.");
        nint module = NativeLibrary.Load(path);
        try
        {
            _call = Marshal.GetDelegateForFunctionPointer<CallFunction>(NativeLibrary.GetExport(module, "ar_dataset_call"));
            _free = Marshal.GetDelegateForFunctionPointer<FreeFunction>(NativeLibrary.GetExport(module, "ar_dataset_free"));
            _module = module;
        }
        catch { NativeLibrary.Free(module); throw; }
    }

    // Windows keeps a loaded library locked, which would stop Studio from removing the add-on.
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            if (_module != 0) NativeLibrary.Free(_module);
            _module = 0;
        }
    }
}
