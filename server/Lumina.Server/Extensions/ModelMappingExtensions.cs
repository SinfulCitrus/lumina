using System.Text.Json;
using Lumina.Server.DTOs;
using Lumina.Server.Models;
using Lumina.Server.Services.Upscaling;

namespace Lumina.Server.Extensions;

/// <summary>
/// C# 14 extension members for clean, zero-boilerplate Entity-to-DTO mapping.
/// </summary>
public static class ModelMappingExtensions
{
    extension(User u)
    {
        public UserDto ToDto() =>
            new(u.Id, u.Username, u.DisplayName, u.IsAdmin, u.AvatarColor, u.CreatedAt);

        public ProfileSummaryDto ToProfileSummary() =>
            new(u.Id, u.Username, u.DisplayName, u.AvatarColor, u.IsAdmin);
    }

    extension(WatchProgress w)
    {
        public WatchProgressDto ToDto() =>
            new(w.PositionSeconds, w.DurationSeconds, w.IsCompleted, w.PreferredVersionId, w.LastWatchedAt);
    }

    extension(MediaVersion v)
    {
        public MediaVersionDto ToDto(Func<Guid?, string?>? resolveStorageNodeName = null) => new(
            v.Id, v.Label, v.IsOriginal, v.UpscalePreset,
            v.Width, v.Height, v.FrameRate, v.VideoCodec, v.AudioCodec,
            v.Bitrate, v.FileSizeBytes,
            DeserializeOrEmpty<SubtitleTrackDto>(v.SubtitlesJson),
            DeserializeOrEmpty<AudioTrackDto>(v.AudioTracksJson),
            DeserializeOrEmpty<ChapterDto>(v.ChaptersJson),
            v.CreatedAt,
            v.StorageNodeId,
            v.StorageNodeId.HasValue ? resolveStorageNodeName?.Invoke(v.StorageNodeId) : null);
    }

    extension(MediaItem m)
    {
        public string GetRelativeFolderPath()
        {
            var original = m.Versions.FirstOrDefault(v => v.IsOriginal) ?? m.Versions.FirstOrDefault();
            if (original is null || string.IsNullOrWhiteSpace(original.FilePath) || string.IsNullOrWhiteSpace(m.Library?.Path))
                return string.Empty;

            var fileDir = Path.GetDirectoryName(original.FilePath);
            if (string.IsNullOrEmpty(fileDir)) return string.Empty;

            var rel = Path.GetRelativePath(m.Library.Path, fileDir);
            if (rel == "." || rel.StartsWith("..", StringComparison.Ordinal))
                return string.Empty;

            return rel.Replace('\\', '/');
        }

        public MediaItemSummaryDto ToSummary(WatchProgress? progress) => new(
            m.Id, m.LibraryId, m.Library.Type,
            m.GetRelativeFolderPath(),
            m.SeriesId, m.Series?.Title, m.SeasonNumber, m.EpisodeNumber,
            m.Title, m.Year, m.Rating, m.DurationSeconds,
            m.PosterPath is not null ? $"/api/v1/media/images/item/{m.Id}/poster" : null,
            m.BackdropPath is not null ? $"/api/v1/media/images/item/{m.Id}/backdrop" : null,
            m.Versions.Any(v => !v.IsOriginal),
            m.Versions.Count > 0 ? m.Versions.Max(v => v.Height) : 0,
            progress?.ToDto());

        public MediaItemDetailDto ToDetail(
            WatchProgress? progress,
            Guid? nextEpisodeId,
            Func<Guid?, string?>? resolveStorageNodeName = null) => new(
            m.Id, m.LibraryId, m.Library.Type,
            m.SeriesId, m.Series?.Title, m.SeasonNumber, m.EpisodeNumber,
            m.Title, m.Overview, m.Year, m.Rating, m.DurationSeconds,
            m.PosterPath is not null ? $"/api/v1/media/images/item/{m.Id}/poster" : null,
            m.BackdropPath is not null ? $"/api/v1/media/images/item/{m.Id}/backdrop" : null,
            DeserializeOrEmpty<string>(m.GenresJson),
            [.. m.Versions.OrderByDescending(v => !v.IsOriginal).ThenByDescending(v => v.Height).Select(v => v.ToDto(resolveStorageNodeName))],
            progress?.ToDto(),
            nextEpisodeId);
    }

    extension(Series s)
    {
        public SeriesSummaryDto ToSummary() => new(
            s.Id, s.LibraryId, s.Title, s.Year, s.Rating,
            s.PosterPath is not null ? $"/api/v1/media/images/series/{s.Id}/poster" : null,
            s.BackdropPath is not null ? $"/api/v1/media/images/series/{s.Id}/backdrop" : null,
            s.Episodes.Select(e => e.SeasonNumber ?? 1).Distinct().Count(),
            s.Episodes.Count,
            s.Episodes.Any(e => e.Versions.Any(v => !v.IsOriginal)));
    }

    extension(UpscaleJob j)
    {
        public UpscaleJobDto ToDto()
        {
            var preset = UpscalePresetCatalog.GetById(j.PresetId);
            return new UpscaleJobDto(
                j.Id, j.MediaItemId,
                j.MediaItem?.Title ?? "Unknown",
                j.MediaItem?.Series?.Title,
                j.MediaItem?.SeasonNumber,
                j.MediaItem?.EpisodeNumber,
                j.MediaItem?.PosterPath is not null ? $"/api/v1/media/images/item/{j.MediaItemId}/poster" : null,
                j.SourceVersionId, j.ResultVersionId,
                j.Engine, j.PresetId, preset?.Name ?? j.PresetId,
                j.TargetHeight, j.Status,
                j.ProgressPercent, j.CurrentStage, j.CurrentFps, j.EtaSeconds, j.ErrorMessage,
                j.CreatedAt, j.StartedAt, j.CompletedAt, j.AssignedNodeName);
        }
    }

    private static List<T> DeserializeOrEmpty<T>(string json)
    {
        try { return JsonSerializer.Deserialize<List<T>>(json) ?? []; }
        catch { return []; }
    }
}
