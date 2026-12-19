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
    private static bool _bootstrapInitialized;

    public static void EnsureRegistered(params Type[] modelTypes)
    {
        lock (Sync)
        {
            if (!_bootstrapInitialized)
            {
                Harmony logSuppressor = new("sts2_lan_connect.tests.protocol-log-suppressor");
                MethodInfo suppress = typeof(LanConnectTestModelDb)
                    .GetMethod(nameof(SuppressGodotLog), BindingFlags.Static | BindingFlags.NonPublic)!;
                foreach (MethodInfo method in typeof(Log).GetMethods(BindingFlags.Public | BindingFlags.Static)
                             .Where(static m => m.ReturnType == typeof(void)
                                                && m.GetParameters().FirstOrDefault()?.ParameterType == typeof(string)))
                {
                    logSuppressor.Patch(method, prefix: new HarmonyMethod(suppress));
                }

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

    private static bool SuppressGodotLog() => false;
}
