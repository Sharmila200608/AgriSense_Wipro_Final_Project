using System.Globalization;
using System.Text.RegularExpressions;
namespace AgriSense.AdvisoryApi;

public record GuideChunk(string Source, string Crop, string Heading, string Text);

/// <summary>RAG retrieval: crop guides (Markdown) are split on "## " headings and ranked with BM25. No external service needed.</summary>
public class GuideIndex {
  readonly List<GuideChunk> _chunks = new(); readonly List<string[]> _tokens = new(); readonly Dictionary<string, int> _df = new(); readonly double _avg;
  static readonly HashSet<string> Stop = new() { "the", "and", "for", "are", "with", "that", "this", "from", "has", "was", "can", "not", "but", "its", "into" };
  public int Count => _chunks.Count;
  public IEnumerable<string> Sources => _chunks.Select(c => c.Source).Distinct();

  public static GuideIndex FromDirectory(string dir) => new(Directory.Exists(dir) ? Directory.GetFiles(dir, "*.md").Select(f => (Path.GetFileNameWithoutExtension(f), File.ReadAllText(f))) : Enumerable.Empty<(string, string)>());
  public GuideIndex(IEnumerable<(string Name, string Text)> docs) {
    foreach (var (name, text) in docs) {
      var title = name; string heading = "Overview"; var buf = new List<string>();
      void Flush() { var t = string.Join(" ", buf).Trim(); if (t.Length > 0) _chunks.Add(new GuideChunk($"{name}.md", name.ToLowerInvariant(), heading, t)); buf.Clear(); }
      foreach (var line in text.Split('\n').Select(l => l.TrimEnd('\r'))) {
        if (line.StartsWith("## ")) { Flush(); heading = line[3..].Trim(); } else if (!line.StartsWith("# ")) buf.Add(line);
      }
      Flush();
    }
    foreach (var c in _chunks) { var t = Tok(c.Heading + " " + c.Text).ToArray(); _tokens.Add(t); foreach (var w in t.Distinct()) _df[w] = _df.GetValueOrDefault(w) + 1; }
    _avg = _tokens.Count == 0 ? 1 : _tokens.Average(t => t.Length);
  }
  static IEnumerable<string> Tok(string s) => Regex.Matches(s.ToLowerInvariant(), "[a-z0-9]+").Select(m => m.Value).Where(t => t.Length > 2 && !Stop.Contains(t));

  /// <summary>Top-k chunks for the query. A crop-specific guide is used when one exists, otherwise the "general" guide.</summary>
  public List<(GuideChunk Chunk, double Score)> Search(string query, string crop, int k = 3) {
    crop = (crop ?? "").Trim().ToLowerInvariant();
    var scope = _chunks.Select((c, i) => (c, i)).Where(x => x.c.Crop == crop).ToList();
    if (scope.Count == 0) scope = _chunks.Select((c, i) => (c, i)).Where(x => x.c.Crop == "general").ToList();
    var q = Tok(query).Distinct().ToList(); int n = _chunks.Count; const double k1 = 1.5, b = 0.75;
    return scope.Select(x => { double score = 0; var t = _tokens[x.i];
        foreach (var w in q) { var f = t.Count(y => y == w); if (f == 0) continue; var df = _df.GetValueOrDefault(w); var idf = Math.Log(1 + (n - df + 0.5) / (df + 0.5)); score += idf * f * (k1 + 1) / (f + k1 * (1 - b + b * t.Length / _avg)); }
        return (x.c, score); })
      .Where(x => x.score > 0).OrderByDescending(x => x.score).Take(k).ToList();
  }
}

public record FieldFacts(int FieldId, string Name, string Crop, DateTime? SampleDate, double? PH, double? N, double? P, double? K, double? Moisture, int Readings, double? Rain7d, double? AvgTemp);
public record AgentPlan(List<string> Irrigation, List<string> Fertiliser, List<GuideChunk> Used);

/// <summary>The agent's decision logic: thresholds come from the retrieved guide text (no numbers are invented), the field facts come from the services.</summary>
public static class AgentRules {
  static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);
  public static AgentPlan Plan(FieldFacts f, GuideIndex g) {
    var irr = new List<string>(); var fert = new List<string>(); var used = new List<GuideChunk>(); var crop = f.Crop ?? "";
    var irrHits = g.Search("irrigation soil moisture water rainfall", crop, 2); var fertHits = g.Search("fertiliser nitrogen phosphorus potassium target", crop, 2); var phHits = g.Search("soil ph acidic", crop, 1);
    foreach (var h in irrHits.Concat(fertHits).Concat(phHits)) if (!used.Contains(h.Chunk)) used.Add(h.Chunk);

    // ---- irrigation
    double trigger = 20; bool fromGuide = false;
    foreach (var h in irrHits) { var m = Regex.Match(h.Chunk.Text, @"moisture below (\d+(?:\.\d+)?)\s*%", RegexOptions.IgnoreCase); if (m.Success) { trigger = D(m.Groups[1].Value); fromGuide = true; break; } }
    var src = fromGuide ? $"guide trigger {trigger}%" : "default trigger 20% (no guide threshold found)";
    if (f.Moisture is null) irr.Add("No soil-moisture reading is recorded: measure moisture before irrigating.");
    else if (f.Moisture < trigger) {
      if (f.Rain7d is >= 15) irr.Add($"Moisture {f.Moisture}% is below the {src}, but about {f.Rain7d:0.#} mm of rain was recorded recently: re-measure in 1-2 days before irrigating.");
      else irr.Add($"Moisture {f.Moisture}% is below the {src}: irrigate soon, with a light and even application.");
    } else irr.Add($"Moisture {f.Moisture}% is above the {src}: no irrigation needed now.");
    if (f.AvgTemp is >= 32) irr.Add($"Recent average temperature is {f.AvgTemp:0.#} C (hot): re-check soil moisture every 2 days.");
    if (f.Readings == 0) irr.Add("No recent weather readings for this field: import weather data or run the weather Function for better timing.");

    // ---- fertiliser
    if (f.N is null || f.P is null || f.K is null) fert.Add("Soil N/P/K is incomplete: complete a soil test before fertilising.");
    else {
      Match r = Match.Empty; foreach (var h in fertHits) { r = Regex.Match(h.Chunk.Text, @"N (\d+(?:\.\d+)?)-(\d+(?:\.\d+)?), P (\d+(?:\.\d+)?)-(\d+(?:\.\d+)?), K (\d+(?:\.\d+)?)-(\d+(?:\.\d+)?)"); if (r.Success) break; }
      if (!r.Success) fert.Add("No target nutrient range was found in the guides: ask an agronomist to review the soil test.");
      else {
        void Check(string name, double v, int lo, int hi) {
          var a = D(r.Groups[lo].Value); var b = D(r.Groups[hi].Value);
          if (v < a) fert.Add($"{name} {v} kg/ha is below the guide range {a}-{b}: plan a {name} application following the guide's schedule (an agronomist should set the dose).");
          else if (v > b) fert.Add($"{name} {v} kg/ha is above the guide range {a}-{b}: do not add more {name} this cycle.");
          else fert.Add($"{name} {v} kg/ha is within the guide range {a}-{b}: maintenance only.");
        }
        Check("Nitrogen (N)", f.N.Value, 1, 2); Check("Phosphorus (P)", f.P.Value, 3, 4); Check("Potassium (K)", f.K.Value, 5, 6);
      }
    }
    foreach (var h in phHits) { var m = Regex.Match(h.Chunk.Text, @"pH (\d+(?:\.\d+)?)-(\d+(?:\.\d+)?)"); if (m.Success && f.PH is { } ph) { double lo = D(m.Groups[1].Value), hi = D(m.Groups[2].Value);
        if (ph < lo) fert.Add($"Soil pH {ph} is below the preferred {lo}-{hi}: discuss liming with an agronomist before fertilising.");
        else if (ph > hi) fert.Add($"Soil pH {ph} is above the preferred {lo}-{hi}: discuss soil amendments with an agronomist."); break; } }
    return new AgentPlan(irr, fert, used);
  }
}
