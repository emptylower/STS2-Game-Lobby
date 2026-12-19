using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;

namespace Sts2LanConnect.ProtocolPlanTests;

internal static class LanConnectTestModelDb
{
    private static readonly object Sync = new();
    private static readonly HashSet<Type> RegisteredTypes = [];
    private static bool _logSuppressed;
    private static bool _bootstrapInitialized;
    private static Action<string>? _logObserver;

    public static void EnsureLogSuppressed()
    {
        lock (Sync)
        {
            if (_logSuppressed)
            {
                return;
            }

            Harmony logSuppressor = new("sts2_lan_connect.tests.protocol-log-suppressor");
            MethodInfo suppress = typeof(LanConnectTestModelDb)
                .GetMethod(nameof(SuppressGodotLog), BindingFlags.Static | BindingFlags.NonPublic)!;
            foreach (MethodInfo method in typeof(Log).GetMethods(BindingFlags.Public | BindingFlags.Static)
                         .Where(static m => m.ReturnType == typeof(void)
                                            && m.GetParameters().FirstOrDefault()?.ParameterType == typeof(string)))
            {
                logSuppressor.Patch(method, prefix: new HarmonyMethod(suppress));
            }

            _logSuppressed = true;
        }
    }

    public static IDisposable CaptureLogs(Action<string> observer)
    {
        EnsureLogSuppressed();
        Action<string>? previous = Interlocked.Exchange(ref _logObserver, observer);
        return new LogCaptureScope(previous);
    }

    public static void EnsureRegistered(params Type[] modelTypes)
    {
        EnsureLogSuppressed();
        lock (Sync)
        {
            if (!_bootstrapInitialized)
            {
                MegaCrit.Sts2.Core.Modding.AssemblyInfo.Init();
                _bootstrapInitialized = true;
            }

            Type[] missing = modelTypes.Where(type => !RegisteredTypes.Contains(type)).Distinct().ToArray();
            if (missing.Length == 0)
            {
                return;
            }

            ModelDb.Init(missing);
            ModelIdSerializationCache.Init();
            ModelDb.InitIds();
            foreach (Type type in missing)
            {
                RegisteredTypes.Add(type);
            }
        }
    }

    private static bool SuppressGodotLog(string __0)
    {
        Volatile.Read(ref _logObserver)?.Invoke(__0);
        return false;
    }

    private sealed class LogCaptureScope(Action<string>? previous) : IDisposable
    {
        public void Dispose() => Interlocked.Exchange(ref _logObserver, previous);
    }
}
