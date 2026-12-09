// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using System.Net.Mime;
using IntroSkipper.Riven;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities.TV;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace IntroSkipper.Controllers;

/// <summary>
/// Manual control of the Riven path: queue the .strm episodes of an episode, season or series,
/// and read what the path has done. Administrators only.
/// </summary>
[Authorize(Policy = Policies.RequiresElevation)]
[ApiController]
[Produces(MediaTypeNames.Application.Json)]
[Route("IntroSkipper/Riven")]
public sealed class RivenController : ControllerBase
{
    private readonly RivenAnalysisQueue _queue;
    private readonly RivenLibrary _library;
    private readonly RivenStateStore _store;

    /// <summary>
    /// Initializes a new instance of the <see cref="RivenController"/> class.
    /// </summary>
    /// <param name="services">The server's services.</param>
    public RivenController(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _queue = (RivenAnalysisQueue)services.GetService(typeof(RivenAnalysisQueue))!;
        _library = (RivenLibrary)services.GetService(typeof(RivenLibrary))!;
        _store = (RivenStateStore)services.GetService(typeof(RivenStateStore))!;
    }

    /// <summary>
    /// Queues the .strm episodes of an episode, season or series for analysis. The fair-use
    /// guard still applies.
    /// </summary>
    /// <param name="itemId">An episode, season or series id.</param>
    /// <param name="force">Analyze episodes whose identity is unchanged too, and ignore retry waits.</param>
    /// <response code="200">The number of episodes queued.</response>
    /// <response code="404">The id is no episode, season or series.</response>
    /// <returns>How many episodes were queued and how many were already waiting.</returns>
    [HttpPost("Analyze/{itemId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<RivenQueueResponse> Analyze([FromRoute] Guid itemId, [FromQuery] bool force = false)
    {
        IReadOnlyList<Episode> episodes = _library.Get(itemId) switch
        {
            Episode episode => [episode],
            Season or Series => _library.EpisodesBelow(itemId),
            _ => [],
        };

        if (episodes.Count == 0 && _library.Get(itemId) is not (Season or Series))
        {
            return NotFound();
        }

        var strm = episodes.Where(StrmTarget.IsStrm).OrderBy(episode => episode.ParentIndexNumber).ThenBy(episode => episode.IndexNumber).ToList();
        var queued = strm.Count(episode => _queue.Enqueue(episode.Id, force, "manual request"));
        return new RivenQueueResponse(queued, strm.Count - queued);
    }

    /// <summary>
    /// Reports the queue, the fair-use guard's last answer and the most recent analyses.
    /// </summary>
    /// <response code="200">The queue, the guard and the recent analyses.</response>
    /// <returns>The status.</returns>
    [HttpGet("Status")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<RivenStatusResponse> Status()
        => new RivenStatusResponse(
            _queue.Pending,
            _queue.LastFairUse?.LimitUsed,
            _queue.LastFairUse?.Reason,
            [.. _queue.History.Select(entry => new RivenHistoryItem(
                entry.ItemId,
                entry.Name,
                entry.Result.Kind.ToString(),
                entry.Result.Detail,
                Math.Round(entry.Result.SecondsRead, 1),
                entry.Result.BytesRead,
                Math.Round(entry.Result.Duration, 1),
                entry.FinishedUtc,
                Math.Round(entry.Elapsed.TotalSeconds, 1)))]);

    /// <summary>
    /// Reports what the Riven path recorded for an episode.
    /// </summary>
    /// <param name="itemId">The episode.</param>
    /// <response code="200">The episode's result.</response>
    /// <response code="404">Nothing recorded.</response>
    /// <returns>The record.</returns>
    [HttpGet("Episode/{itemId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<RivenEpisodeRecord> Episode([FromRoute] Guid itemId)
        => _store.GetEpisode(itemId) is { } record ? record : NotFound();
}

/// <summary>
/// The answer to a manual request.
/// </summary>
/// <param name="Queued">Episodes queued.</param>
/// <param name="Skipped">Episodes already waiting, or waiting after a failure.</param>
public sealed record RivenQueueResponse(int Queued, int Skipped);

/// <summary>
/// The Riven path's status.
/// </summary>
/// <param name="Pending">Episodes waiting.</param>
/// <param name="LimitUsed">Premiumize's last <c>limit_used</c>, when known.</param>
/// <param name="FairUse">The fair-use guard's last answer.</param>
/// <param name="Recent">The most recent analyses, newest last.</param>
public sealed record RivenStatusResponse(int Pending, double? LimitUsed, string? FairUse, IReadOnlyList<RivenHistoryItem> Recent);

/// <summary>
/// One recent analysis.
/// </summary>
/// <param name="ItemId">The episode.</param>
/// <param name="Name">Its name.</param>
/// <param name="Result">What happened.</param>
/// <param name="Detail">Details, masked.</param>
/// <param name="SecondsRead">Seconds of audio read.</param>
/// <param name="BytesRead">Estimated bytes downloaded.</param>
/// <param name="Duration">The episode's duration.</param>
/// <param name="FinishedUtc">When it finished.</param>
/// <param name="ElapsedSeconds">How long it took.</param>
public sealed record RivenHistoryItem(Guid ItemId, string Name, string Result, string Detail, double SecondsRead, long? BytesRead, double Duration, DateTime FinishedUtc, double ElapsedSeconds);
