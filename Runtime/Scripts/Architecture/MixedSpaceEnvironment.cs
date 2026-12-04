namespace MixedSpace
{
    /// <summary>
    /// SDK 共用的环境开关，应在初始化或验证 Token 前设置。
    /// Shared SDK environment switch; configure before initialization or token verification.
    /// </summary>
    public static class MixedSpaceEnvironment
    {
        // true：内网测试；false：正式环境。更改后重新初始化并验证 Token。
        // true: LAN test; false: production. Reinitialize and validate the token after changing it.
        public static bool UseTestEnvironment = false;

        internal static int XrLocServerId => (int)(UseTestEnvironment
            ? MixedSpaceXrLocServer.Test
            : MixedSpaceXrLocServer.Production);
    }
}
