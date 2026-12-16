// Engine profiler capture to a .raw file (development player only).
UnityEngine.Profiling.Profiler.maxUsedMemory = 1024 * 1024 * 1024;
string path = System.IO.Path.Combine(H_OUT, "NAME");
UnityEngine.Profiling.Profiler.logFile = path;
UnityEngine.Profiling.Profiler.enableBinaryLog = true;
UnityEngine.Profiling.Profiler.enabled = true;
for (int i = 0; i < FRAMES; i++) yield return null;
UnityEngine.Profiling.Profiler.enabled = false;
UnityEngine.Profiling.Profiler.logFile = "";
P.Result = path + " supported=" + UnityEngine.Profiling.Profiler.supported + " dev=" + Debug.isDebugBuild;
