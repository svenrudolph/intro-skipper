// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using IntroSkipper.Analyzers;
using IntroSkipper.Analyzers.Credits;
using IntroSkipper.Configuration;
using IntroSkipper.Data;
using IntroSkipper.Db;
using IntroSkipper.FFmpeg;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IntroSkipper.Riven;

/// <summary>
/// Registers the Riven path's services. One call from <see cref="PluginServiceRegistrator"/>, so
/// merges from upstream touch one line there.
/// </summary>
internal static class RivenServices
{
    /// <summary>
    /// Adds the Riven services and their hosted workers.
    /// </summary>
    /// <param name="services">The server's service collection.</param>
    internal static void Register(IServiceCollection services)
    {
        services.AddSingleton<RivenLibrary>();
        services.AddSingleton<ForeignIntroSuppressor>();
        services.AddSingleton(provider => new RivenStateStore(
            Path.Join(IntroSkipperDatabasePaths.GetPluginDirectory(provider.GetRequiredService<IApplicationPaths>()), RivenStateStore.FileName)));
        services.AddSingleton(provider =>
        {
            var loggerFactory = provider.GetRequiredService<ILoggerFactory>();
            var paths = provider.GetRequiredService<IApplicationPaths>();
            var ffmpeg = provider.GetRequiredService<IFFmpegService>();
            var cache = provider.GetRequiredService<DetectionCacheService>();
            var database = provider.GetRequiredService<IntroSkipperDatabase>();
            var analyzer = new RivenEpisodeAnalyzer(
                loggerFactory.CreateLogger<RivenEpisodeAnalyzer>(),
                new RivenStreamResolver(),
                new RivenFfmpeg(loggerFactory.CreateLogger<RivenFfmpeg>(), tempDirectory: paths.TempDirectory),
                provider.GetRequiredService<RivenStateStore>(),
                database,
                () => new ChromaprintAnalyzer(loggerFactory.CreateLogger<ChromaprintAnalyzer>(), ffmpeg, cache, database),
                async (episode, cancellationToken) =>
                {
                    var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
                    var keyframes = new KeyframeAnalyzer(loggerFactory.CreateLogger<KeyframeAnalyzer>(), ffmpeg, cache, config);
                    return PickCredits(await keyframes.DetectCreditsAsync(episode, cancellationToken).ConfigureAwait(false));
                },
                provider.GetRequiredService<TimeProvider>());
            return new RivenAnalysisQueue(
                provider.GetRequiredService<RivenLibrary>(),
                analyzer,
                new FairUseGuard(loggerFactory.CreateLogger<FairUseGuard>(), provider.GetRequiredService<TimeProvider>()),
                provider.GetRequiredService<ForeignIntroSuppressor>(),
                provider.GetRequiredService<ILibraryManager>(),
                provider.GetRequiredService<TimeProvider>(),
                loggerFactory.CreateLogger<RivenAnalysisQueue>(),
                () => Plugin.Instance?.Configuration ?? new PluginConfiguration());
        });
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<RivenAnalysisQueue>());
        services.AddSingleton<RivenPlaybackTrigger>();
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<RivenPlaybackTrigger>());
    }

    /// <summary>
    /// Picks one credits range from the keyframe analyzer's candidates: the one that ends last,
    /// and of those the longest. The Riven path reads one episode at a time, so the season-wide
    /// combination of the regular credits pass does not apply.
    /// </summary>
    /// <param name="candidates">The keyframe analyzer's candidates.</param>
    /// <returns>The credits, or <see langword="null"/>.</returns>
    internal static Segment? PickCredits(IReadOnlyList<AttributedSegment> candidates)
        => candidates
            .Select(candidate => candidate.Segment)
            .Where(segment => segment.Valid)
            .OrderByDescending(segment => segment.End)
            .ThenByDescending(segment => segment.End - segment.Start)
            .FirstOrDefault();
}
