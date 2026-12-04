using System;
using UnityEngine;

namespace MixedSpace.XR
{
    /// <summary>
    /// 内置定位服务共享的求解策略。
    /// Solver strategy shared by the built-in localization services.
    /// </summary>
    public enum MixedSpaceSolverType
    {
        Default = 0,
        /// <summary>使用重力方向约束的 4DoF 求解。Gravity-constrained 4DoF localization.</summary>
        Lean = 1,
        Prior = 2,
        /// <summary>同时使用重力约束和位置先验。Gravity constraint with a position prior.</summary>
        LeanAndPrior = 5
    }

    /// <summary>
    /// 在线请求与本地 C API 共享的求解器标志转换。
    /// Solver flags shared by cloud requests and the local C API.
    /// </summary>
    internal static class MixedSpaceSolver
    {
        internal static int ToFlags(MixedSpaceSolverType solver)
        {
            switch (solver)
            {
                case MixedSpaceSolverType.Default: return 0;
                case MixedSpaceSolverType.Lean: return 1;
                case MixedSpaceSolverType.Prior: return 4;
                case MixedSpaceSolverType.LeanAndPrior: return 5;
                default: throw new ArgumentOutOfRangeException(nameof(solver), "Unsupported solver type.");
            }
        }

        internal static bool UsesPositionPrior(MixedSpaceSolverType solver) => (ToFlags(solver) & 4) != 0;
    }

}
