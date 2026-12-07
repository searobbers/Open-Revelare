using System.Runtime.InteropServices;
using System.Text.Json;
using OpenRevelare.Presentation.MacOS.Native;

namespace OpenRevelare.Presentation.MacOS;

public static class MacOSAddressSearch
{
    public sealed record Result(string Name, string Address);

    // A null result means the service was unavailable. An empty array is a successful search.
    public static async Task<Result[]?> SearchAsync(string query, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        cancellationToken.ThrowIfCancellationRequested();
        MacOSNativeLibraryResolver.Install();
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        GCHandle context = GCHandle.Alloc(result);
        try
        {
            Search(query, GCHandle.ToIntPtr(context), Complete);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            context.Free();
            return null;
        }
        string? json = await result.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken).ConfigureAwait(false);
        return json is null ? null : JsonSerializer.Deserialize<Result[]>(json);
    }

    private static readonly SearchCompletion Complete = (context, json) =>
    {
        GCHandle handle = GCHandle.FromIntPtr(context);
        var result = (TaskCompletionSource<string?>)handle.Target!;
        handle.Free();
        result.TrySetResult(Marshal.PtrToStringUTF8(json));
    };

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SearchCompletion(nint context, nint json);

    [DllImport(MacOSNativeLibraryResolver.LibraryName, EntryPoint = "orwm_search_addresses", ExactSpelling = true)]
    private static extern void Search([MarshalAs(UnmanagedType.LPUTF8Str)] string query, nint context, SearchCompletion callback);
}
