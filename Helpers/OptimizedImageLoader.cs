using System;
using System.Net.Http;
using AsyncImageLoader;
using AsyncImageLoader.Loaders;

namespace MdModManager.Helpers;

public static class OptimizedImageLoader
{
    public static IAsyncImageLoader ChartCoverLoader { get; } =
        new RamCachedWebImageLoader(HttpHelper.CreateOptimizedClient(TimeSpan.FromSeconds(30)), true);
}
