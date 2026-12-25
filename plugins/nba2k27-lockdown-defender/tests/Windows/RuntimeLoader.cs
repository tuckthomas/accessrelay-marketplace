using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

internal static class AutomaticCaptureModelChecks
{
    internal static void LoadRuntime(string runtimeRoot)
    {
        runtimeRoot = Path.GetFullPath(runtimeRoot);
        string runtime = Path.Combine(runtimeRoot, "onnxruntime.dll");
        var paths = new[] { runtimeRoot }.Concat(Directory.EnumerateFiles(Path.Combine(runtimeRoot, "CudaRuntime"), "*.dll", SearchOption.AllDirectories)
            .Select(Path.GetDirectoryName).OfType<string>().Distinct());
        Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator, paths) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
        OrtEnv.DisableDllImportResolver = true;
        NativeLibrary.SetDllImportResolver(typeof(OrtEnv).Assembly, (name, _, _) => name is "onnxruntime" or "onnxruntime.dll" ? NativeLibrary.Load(runtime) : 0);
    }
}
