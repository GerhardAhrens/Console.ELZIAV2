namespace Console.ELIZA
{
    using System;
    using System.Collections.Generic;
    using System.ComponentModel.Design.Serialization;
    using System.Diagnostics;
    using System.Globalization;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using System.Text.RegularExpressions;

    public enum ElizaTopic
    {
        None,
        Emotion,
        Family,
        Desire,
        Reason,
        Hobby
    }

    public sealed class ElizaRuleSet
    {
        public List<ElizaRule> Rules { get; set; } = new();
    }

    [DebuggerDisplay("{this.Pattern}")]
    public class ElizaRule
    {
        public string Id { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;

        public Regex Regex { get; init; } = null!;
        public ElizaTopic Topic { get; init; }

        public int Priority { get; init; }
        public int ContextWeight { get; init; }
        public int EmotionLevel { get; init; }

        public IReadOnlyList<ElizaResponse> Responses { get; init; } = Array.Empty<ElizaResponse>();
        public IReadOnlyList<string> FollowUps { get; init; } = Array.Empty<string>();

        public IReadOnlyList<string> ExcludeIf { get; init; } = Array.Empty<string>();
        public IReadOnlyList<ElizaTopic> OnlyIfContext { get; init; } = Array.Empty<ElizaTopic>();
    }

    public class ElizaRuleDto
    {
        public string Id { get; set; } = string.Empty;
        public string Description { get; set; }
        public bool Enabled { get; set; } = true;

        // Match-Logik
        public string Pattern { get; set; }
        public List<string> Triggers { get; set; }
        public string MatchMode { get; set; } = "any"; // any | all

        // Kontext
        public ElizaTopic Topic { get; set; }
        public int Priority { get; set; }
        public int ContextWeight { get; set; } = 1;
        public int EmotionLevel { get; set; } = 1;

        // Antworten
        public List<ElizaResponseDto> Responses { get; set; } = new();
        public List<string> FollowUps { get; set; }

        // Einschränkungen
        public List<string> ExcludeIf { get; set; }
        public List<ElizaTopic> OnlyIfContext { get; set; }
    }

    public class ElizaRuleSetDto
    {
        public List<ElizaRuleDto> Rules { get; set; } = new();
    }

    public class ElizaResponseDto
    {
        public string Text { get; set; } = string.Empty;
        public string Type { get; set; } = "neutral"; // question, support, reflection
        public int Weight { get; set; } = 1;
    }

    public class ElizaResponse
    {
        public string Text { get; init; } = string.Empty;
        public string Type { get; init; } = "neutral";
        public int Weight { get; init; }
    }

    public static class ElizaRuleFactory
    {
        public static ElizaRule Create(ElizaRuleDto dto)
        {
            if (dto.Enabled == false)
            {
                throw new InvalidOperationException($"Rule '{dto.Id}' is disabled");
            }

            if (string.IsNullOrWhiteSpace(dto.Id))
            {
                throw new InvalidOperationException("Rule ohne ID");
            }

            Regex regex = BuildRegex(dto);

            return new ElizaRule
            {
                Id = dto.Id,
                Description = dto.Description ?? dto.Id,
                Regex = regex,
                Topic = dto.Topic,
                Priority = dto.Priority,
                ContextWeight = Math.Max(1, dto.ContextWeight),
                EmotionLevel = dto.EmotionLevel,

                Responses = dto.Responses
                    .Where(r => !string.IsNullOrWhiteSpace(r.Text))
                    .Select(r => new ElizaResponse
                    {
                        Text = r.Text,
                        Type = r.Type,
                        Weight = Math.Max(1, r.Weight)
                    }).ToList(),

                FollowUps = dto.FollowUps ?? new List<string>(),
                ExcludeIf = dto.ExcludeIf ?? new List<string>(),
                OnlyIfContext = dto.OnlyIfContext ?? new List<ElizaTopic>()
            };
        }

        private static Regex BuildRegex(ElizaRuleDto dto)
        {
            if (string.IsNullOrWhiteSpace(dto.Pattern) == false)
            {
                return new Regex(dto.Pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);
            }

            if (dto.Triggers is { Count: > 0 })
            {
                var escaped = dto.Triggers.Select(Regex.Escape);
                var join = dto.MatchMode == "all" ? string.Join(".*", escaped) : string.Join("|", escaped);

                return new Regex(@"\b(" + join + @")\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
            }

            throw new InvalidOperationException($"Rule '{dto.Id}' hat weder Pattern noch Triggers");
        }
    }

    public static class ElizaRuleLoader
    {
        private static JsonSerializerOptions options;
        public static List<ElizaRule> Load(string path)
        {
            var json = File.ReadAllText(path);

            options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                Converters =
                {
                    new JsonStringEnumConverter()
                }
            };

            var dtoSet = JsonSerializer.Deserialize<ElizaRuleSetDto>(json, options)
                         ?? throw new InvalidOperationException("Regeldatei leer");

            var rules = new List<ElizaRule>();

            foreach (var dto in dtoSet.Rules)
            {
                try
                {
                    if (dto.Enabled == false)
                    {
                        continue;
                    }

                    rules.Add(ElizaRuleFactory.Create(dto));
                }
                catch (Exception ex)
                {
                    // 🔥 bewusst nicht abbrechen
                    Console.WriteLine($"[ELIZA] Regel ignoriert: {dto.Id} – {ex.Message}");
                }
            }

            return rules;
        }
    }

    public class ElizaContextItem
    {
        private DateTime _lastUpdated;

        public ElizaContextItem(ElizaTopic topic, string keyword, int weight)
        {
            this.Topic = topic;
            this.Keyword = keyword;
            this.Weight = Math.Max(1, weight);
            this._lastUpdated = DateTime.UtcNow;
        }

        public ElizaTopic Topic { get; }
        public string Keyword { get; }
        public int Weight { get; }

        public int TurnsSinceUpdate { get; private set; }

        public void Refresh(string keyword)
        {
            this.TurnsSinceUpdate = 0;
            this._lastUpdated = DateTime.UtcNow;
        }

        public void IncrementTurn() => TurnsSinceUpdate++;

        public bool IsExpired(int baseMaxTurns, TimeSpan baseTimeout)
        {
            var maxTurns = baseMaxTurns * Weight;
            var timeout = TimeSpan.FromTicks(baseTimeout.Ticks * Weight);

            return TurnsSinceUpdate >= maxTurns || DateTime.UtcNow - _lastUpdated > timeout;
        }
    }

    public class ElizaContextManager
    {
        public int BaseMaxTurns { get; init; } = 2;
        public TimeSpan BaseTimeout { get; init; } = TimeSpan.FromSeconds(30);

        private readonly List<ElizaContextItem> _contexts = new();

        public ElizaContextItem Current =>
            this._contexts.OrderByDescending(c => c.Weight).ThenBy(c => c.TurnsSinceUpdate).FirstOrDefault();

        // 🔥 Kontext hinzufügen mit Verdrängung
        public void AddOrReplace(ElizaTopic topic, string keyword, int weight)
        {
            // gleiches Thema → refresh
            var existing = _contexts.FirstOrDefault(c => c.Topic == topic);
            if (existing != null)
            {
                existing.Refresh(keyword);
                return;
            }

            var newContext = new ElizaContextItem(topic, keyword, weight);

            if (_contexts.Count == 0)
            {
                _contexts.Add(newContext);
                return;
            }

            var strongest = Current;

            // 🏆 wichtiger → verdrängt
            if (strongest != null && weight > strongest.Weight)
            {
                _contexts.Clear();
                _contexts.Add(newContext);
            }
            else
            {
                // ➕ weniger wichtig → nur merken
                _contexts.Add(newContext);
            }
        }

        public void IncrementTurns()
        {
            foreach (var ctx in _contexts)
                ctx.IncrementTurn();

            Cleanup();
        }

        private void Cleanup()
        {
            _contexts.RemoveAll(c =>
                c.IsExpired(BaseMaxTurns, BaseTimeout));
        }

        public bool HasContext => _contexts.Count > 0;
    }

    public class ElizaBot
    {
        private readonly List<ElizaRule> _rules;
        private readonly ElizaContextManager _contextManager;
        private readonly Dictionary<string, string> _reflections;
        private readonly Random _random = new();

        public ElizaBot(string ruleFilePath)
        {
            _rules = ElizaRuleLoader.Load(ruleFilePath);

            _contextManager = new ElizaContextManager
            {
                BaseMaxTurns = 2,
                BaseTimeout = TimeSpan.FromSeconds(30)
            };

            _reflections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "ich", "du" },
            { "du", "ich" },
            { "mein", "dein" },
            { "dein", "mein" },
            { "mir", "dir" },
            { "dir", "mir" },
            { "mich", "dich" },
            { "dich", "mich" },
            { "bin", "bist" },
            { "bist", "bin" }
        };
        }

        // ------------------------------------------------------

        public string Respond(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return GetFallbackResponse();

            input = input.ToLowerInvariant();

            var matches = new List<(ElizaRule Rule, Match Match)>();

            foreach (var rule in _rules)
            {
                // Kontextabhängige Regeln prüfen
                if (rule.OnlyIfContext.Any() &&
                    (!_contextManager.HasContext ||
                     !_contextManager.Current!.Topic.In(rule.OnlyIfContext)))
                    continue;

                var match = rule.Regex.Match(input);
                if (!match.Success)
                    continue;

                // Ausschlusswörter prüfen
                if (rule.ExcludeIf.Any(e => input.Contains(e, StringComparison.OrdinalIgnoreCase)))
                    continue;

                matches.Add((rule, match));
            }

            if (matches.Count > 0)
            {
                // Höchste Priorität gewinnt
                var bestPriority = matches.Max(m => m.Rule.Priority);

                var selected = matches
                    .Where(m => m.Rule.Priority == bestPriority)
                    .OrderBy(_ => _random.Next()).First();

                // 🔥 Kontext hinzufügen / verdrängen
                _contextManager.AddOrReplace(selected.Rule.Topic, ExtractKeyword(selected.Match), selected.Rule.ContextWeight);

                return BuildResponse(selected.Rule, selected.Match);
            }

            // ❌ Kein Match → Kontexte altern lassen
            _contextManager.IncrementTurns();

            return RespondFromContext();
        }

        // ------------------------------------------------------

        private string RespondFromContext()
        {
            var ctx = _contextManager.Current;
            if (ctx == null)
            {
                return GetFallbackResponse();
            }

            return ctx.Topic switch
            {
                ElizaTopic.Emotion =>
                    $"Du hast vorhin erwähnt, dass du dich {ctx.Keyword} fühlst. " +
                    "Möchtest du darauf zurückkommen?",

                ElizaTopic.Family =>
                    "Vorhin ging es um deine Familie. " +
                    "Wie beschäftigt dich das gerade?",

                ElizaTopic.Desire =>
                    $"Du wolltest vorhin {ctx.Keyword}. " +
                    "Was hält dich davon ab?",

                _ => GetFallbackResponse()
            };
        }

        // ------------------------------------------------------

        private string BuildResponse(ElizaRule rule, Match match)
        {
            var response = SelectWeightedResponse(rule.Responses);

            var reflectedGroups = match.Groups.Cast<Group>().Select(g => Reflect(g.Value)).ToArray();

            return string.Format(CultureInfo.CurrentCulture,response.Text, reflectedGroups);
        }

        private ElizaResponse SelectWeightedResponse(IEnumerable<ElizaResponse> responses)
        {
            var totalWeight = responses.Sum(r => r.Weight);
            var roll = _random.Next(1, totalWeight + 1);

            var sum = 0;
            foreach (var r in responses)
            {
                sum += r.Weight;
                if (roll <= sum)
                {
                    return r;
                }
            }

            return responses.First();
        }

        private static string ExtractKeyword(Match match)
        {
            return match.Groups.Count > 1 ? match.Groups[1].Value : match.Value;
        }

        private string Reflect(string text)
        {
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            for (int i = 0; i < words.Length; i++)
            {
                if (_reflections.TryGetValue(words[i], out var reflected))
                {
                    words[i] = reflected;
                }
            }

            return string.Join(" ", words);
        }

        private string GetFallbackResponse()
        {
            string[] fallback =
            {
            "Erzähl mir mehr davon.",
            "Warum denkst du das?",
            "Wie fühlst du dich dabei?",
            "Das ist interessant. Fahre fort.",
            "Kannst du das näher erklären?"
            };

            return fallback[_random.Next(fallback.Length)];
        }
    }

    public static class ElizaExtensions
    {
        public static bool In<T>(this T value, IEnumerable<T> values)
            => values.Contains(value);
    }
}
