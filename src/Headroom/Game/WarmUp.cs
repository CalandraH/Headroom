using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace Headroom.Game;

/// <summary>
/// Does the one-time work of the first ticks on a pool thread when the plugin starts: compiling Headroom's own code
/// and opening the game sheets it reads. Otherwise the game's thread waits for it: the first tick after a login and
/// after a plugin update took 61 and 72 ms on 2026-12-08 (Dalamud's hitch warnings). It only compiles and reads;
/// nothing of Headroom runs here.
/// </summary>
internal static class WarmUp
{
    private const BindingFlags All = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static
                                     | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>Methods compiled ahead, how long it took, and whether the plugin stopped first.</summary>
    public readonly record struct Result(int Methods, long Ms, bool Cancelled);

    /// <summary>Starts it; <paramref name="stop"/> ends it early when the plugin stops.</summary>
    public static Task<Result> Start(IDataManager data, IPluginLog log, CancellationToken stop) => Task.Run(() =>
    {
        var watch = Stopwatch.StartNew();
        try
        {
            data.GetExcelSheet<World>().GetRowOrDefault(0);
            data.GetExcelSheet<TerritoryType>().GetRowOrDefault(0);
        }
        catch (Exception e)
        {
            log.Debug(e, "Headroom couldn't open the game sheets ahead; they open on first use.");
        }
        var methods = 0;
        // The once-a-second tick first: the first tick waits for this, at most a few seconds.
        foreach (var type in Types(typeof(WarmUp).Assembly).OrderBy(Order))
        {
            if (stop.IsCancellationRequested)
                return new Result(methods, watch.ElapsedMilliseconds, true);
            if (type.ContainsGenericParameters)
                continue;
            foreach (var method in type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)))
            {
                if (method.IsAbstract || method.ContainsGenericParameters || (method.IsStatic && method.IsConstructor)
                    || (method.Attributes & MethodAttributes.PinvokeImpl) != 0
                    || (method.MethodImplementationFlags & (MethodImplAttributes.InternalCall | MethodImplAttributes.Runtime)) != 0)
                    continue;
                try
                {
                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
                    methods++;
                }
                catch (Exception)
                {
                    // Some can't be compiled ahead; they compile on first use, as before.
                }
            }
        }
        return new Result(methods, watch.ElapsedMilliseconds, false);
    });

    /// <summary>The service and its helpers (lambdas included) first, then the decisions, then the window.</summary>
    private static int Order(Type type)
    {
        while (type.DeclaringType is { } outer)
            type = outer;
        return type == typeof(HeadroomService) ? 0
            : type.Namespace == "Headroom.Core" ? 1
            : type.Namespace == "Headroom.Game" ? 2
            : 3;
    }

    private static IEnumerable<Type> Types(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.OfType<Type>();
        }
    }
}
