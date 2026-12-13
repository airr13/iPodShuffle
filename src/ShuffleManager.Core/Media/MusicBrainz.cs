using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ShuffleManager.Core.Util;

namespace ShuffleManager.Core.Media
{
    public sealed class MbArtist
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Disambiguation { get; set; }
        public string Country { get; set; }
        public int Score { get; set; }
        public override string ToString() =>
            Name + (string.IsNullOrEmpty(Disambiguation) ? "" : " (" + Disambiguation + ")") + (string.IsNullOrEmpty(Country) ? "" : " · " + Country);
    }

    public sealed class MbReleaseGroup
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string PrimaryType { get; set; }
        public List<string> SecondaryTypes { get; set; } = new List<string>();
        public uint Year { get; set; }
        public string ArtistName { get; set; }
        public bool IsSingleOrEp => PrimaryType == "Single" || PrimaryType == "EP";
        public string CoverUrl => "https://coverartarchive.org/release-group/" + Id + "/front-500";
    }

    public sealed class MbTrack
    {
        public int Disc { get; set; }
        public int Number { get; set; }
        public int TrackCount { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public TimeSpan Length { get; set; }
    }

    public sealed class MbAlbumDetails
    {
        public string ReleaseId { get; set; }
        public string Genre { get; set; }
        public List<MbTrack> Tracks { get; } = new List<MbTrack>();
    }

    /// <summary>
    /// MusicBrainz web service client (free, no key). Respects the 1 request/second limit.
    /// </summary>
    public sealed class MusicBrainzClient
    {
        private const string Base = "https://musicbrainz.org/ws/2/";
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private static DateTime _last = DateTime.MinValue;
        private readonly HttpClient _http;

        public MusicBrainzClient()
        {
            _http = Http.Create();
            _http.Timeout = TimeSpan.FromSeconds(30);
            _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        }

        private async Task<object> GetAsync(string pathAndQuery, CancellationToken ct)
        {
            await Gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var wait = _last.AddMilliseconds(1100) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
                for (int attempt = 0; ; attempt++)
                {
                    _last = DateTime.UtcNow;
                    using (var resp = await _http.GetAsync(Base + pathAndQuery, ct).ConfigureAwait(false))
                    {
                        if ((int)resp.StatusCode == 503 && attempt < 3) { await Task.Delay(1500 * (attempt + 1), ct).ConfigureAwait(false); continue; }
                        if (!resp.IsSuccessStatusCode) throw new System.IO.IOException("MusicBrainz didn't answer (HTTP " + (int)resp.StatusCode + "). Try again in a minute.");
                        return Json.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                    }
                }
            }
            catch (HttpRequestException ex)
            {
                throw new System.IO.IOException("Couldn't reach MusicBrainz. Check your internet connection.", ex);
            }
            finally { Gate.Release(); }
        }

        public async Task<List<MbArtist>> SearchArtistsAsync(string name, CancellationToken ct)
        {
            var q = Uri.EscapeDataString("artist:\"" + name.Replace("\"", "") + "\" OR \"" + name.Replace("\"", "") + "\"");
            return ParseArtists(await GetAsync("artist?fmt=json&limit=8&query=" + q, ct).ConfigureAwait(false));
        }

        internal static List<MbArtist> ParseArtists(object j) =>
            Json.Arr(j, "artists").Select(a => new MbArtist
            {
                Id = Json.Str(a, "id"),
                Name = Json.Str(a, "name"),
                Disambiguation = Json.Str(a, "disambiguation"),
                Country = Json.Str(a, "country"),
                Score = (int)(Json.Num(a, "score") ?? 0),
            }).Where(a => a.Id != null).ToList();

        /// <summary>Studio albums, singles and EPs (live albums and compilations included, flagged by SecondaryTypes).</summary>
        public async Task<List<MbReleaseGroup>> GetReleaseGroupsAsync(MbArtist artist, CancellationToken ct)
        {
            var all = new List<MbReleaseGroup>();
            for (int offset = 0; offset < 400; offset += 100)
            {
                var j = await GetAsync("release-group?fmt=json&limit=100&offset=" + offset + "&type=album|single|ep&artist=" + artist.Id, ct).ConfigureAwait(false);
                var page = ParseReleaseGroups(j, artist.Name);
                all.AddRange(page);
                if (page.Count < 100) break;
            }
            return all.OrderBy(r => r.IsSingleOrEp).ThenByDescending(r => r.Year).ToList();
        }

        internal static List<MbReleaseGroup> ParseReleaseGroups(object j, string artistName) =>
            Json.Arr(j, "release-groups").Select(r => new MbReleaseGroup
            {
                Id = Json.Str(r, "id"),
                Title = Json.Str(r, "title"),
                PrimaryType = Json.Str(r, "primary-type"),
                SecondaryTypes = Json.Arr(r, "secondary-types").OfType<string>().ToList(),
                Year = ParseYear(Json.Str(r, "first-release-date")),
                ArtistName = artistName,
            }).Where(r => r.Id != null).ToList();

        /// <summary>Picks a representative release of the group and returns its tracklist and genre.</summary>
        public async Task<MbAlbumDetails> GetAlbumAsync(MbReleaseGroup rg, CancellationToken ct)
        {
            var j = await GetAsync("release?fmt=json&limit=25&inc=recordings+artist-credits+media&status=official&release-group=" + rg.Id, ct).ConfigureAwait(false);
            var details = ParseAlbum(j, rg.ArtistName);
            try
            {
                var g = await GetAsync("release-group/" + rg.Id + "?fmt=json&inc=genres", ct).ConfigureAwait(false);
                details.Genre = Json.Arr(g, "genres").OrderByDescending(x => Json.Num(x, "count") ?? 0).Select(x => Json.Str(x, "name")).FirstOrDefault();
                if (details.Genre != null) details.Genre = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(details.Genre);
            }
            catch (System.IO.IOException) { }
            return details;
        }

        internal static MbAlbumDetails ParseAlbum(object j, string artistName)
        {
            var releases = Json.Arr(j, "releases");
            // Prefer digital media, then CD; then the earliest date; then the most common track count.
            var best = releases
                .OrderBy(r => Json.Arr(r, "media").Any(m => Json.Str(m, "format") == "Digital Media") ? 0 : Json.Arr(r, "media").Any(m => (Json.Str(m, "format") ?? "").Contains("CD")) ? 1 : 2)
                .ThenBy(r => Json.Str(r, "date") ?? "9999")
                .FirstOrDefault();
            var d = new MbAlbumDetails();
            if (best == null) return d;
            d.ReleaseId = Json.Str(best, "id");
            var media = Json.Arr(best, "media");
            int total = media.Sum(m => Json.Arr(m, "tracks").Count);
            foreach (var m in media)
            {
                int disc = (int)(Json.Num(m, "position") ?? 1);
                var tracks = Json.Arr(m, "tracks");
                foreach (var t in tracks)
                {
                    var credit = string.Concat(Json.Arr(t, "artist-credit").Select(c => (Json.Str(c, "name") ?? "") + (Json.Str(c, "joinphrase") ?? "")));
                    d.Tracks.Add(new MbTrack
                    {
                        Disc = media.Count > 1 ? disc : 0,
                        Number = (int)(Json.Num(t, "position") ?? 0),
                        TrackCount = tracks.Count,
                        Title = Json.Str(t, "title") ?? Json.Str(t, "recording.title"),
                        Artist = string.IsNullOrWhiteSpace(credit) ? artistName : credit,
                        Length = TimeSpan.FromMilliseconds(Json.Num(t, "length") ?? Json.Num(t, "recording.length") ?? 0),
                    });
                }
            }
            return d;
        }

        private static uint ParseYear(string date) =>
            date != null && date.Length >= 4 && uint.TryParse(date.Substring(0, 4), out var y) ? y : 0;
    }
}
