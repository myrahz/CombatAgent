using ExileCore2;
using ExileCore2.Shared.Attributes;
using ExileCore2.Shared.Nodes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

namespace CombatAgent.Core.Combat.Rules
{
    // A condition with a name, saved in the profile (Rules > Named Conditions). Any rule condition
    // can use the name as if it were a built-in value, e.g. a Condition of
    //   "BuffCharges(\"frenzy_charge\") >= 2 && InDanger"
    // with InDanger defined once as
    //   "HPPercent < 0.7 || NearbyMonsters(20) >= 6".
    // Changing InDanger's expression changes every rule that uses it. A named condition may use
    // other named conditions.
    public class NamedCondition
    {
        public override string ToString() => Name?.Value ?? "Condition";

        [Menu("Name", "Letters, digits and _ only, starting with a letter. Use it in any rule's Condition. Must not be the name of a built-in value (HPPercent, TargetIsElite, ...)")]
        public TextNode Name { get; set; } = new("InDanger");

        [Menu("Expression", "Boolean expression, written like a rule Condition: HPPercent < 0.7 || NearbyMonsters(20) >= 6")]
        public TextNode Expression { get; set; } = new("Always");
    }

    // Replaces named conditions in a rule's Condition with their expressions, in brackets, before
    // the Condition is compiled. Names inside "string literals", member access (x.Name) and calls
    // (Name(...)) are left alone.
    public static class ConditionMacros
    {
        private const int MaxDepth = 10;

        private static readonly Dictionary<string, string> _defs = new(StringComparer.Ordinal);
        private static readonly List<(string name, string expr)> _snapshot = new();

        // Bumped whenever the set of named conditions changes, so rules know to expand again.
        public static int Version { get; private set; }

        // Built-in names of RuleState (HPPercent, NearbyMonsters, ...). A named condition with one
        // of these names would shadow it, so such names are rejected.
        private static readonly HashSet<string> Reserved = new(
            typeof(RuleState).GetMembers(BindingFlags.Public | BindingFlags.Instance)
                .Select(m => m.Name), StringComparer.Ordinal);

        private static readonly HashSet<string> _warned = new();

        // Called once per tick with the menu's list. Cheap when nothing changed.
        public static void Update(IReadOnlyList<NamedCondition> list)
        {
            int n = list?.Count ?? 0;
            bool same = n == _snapshot.Count;
            for (int i = 0; same && i < n; i++)
            {
                var c = list[i];
                same = c?.Name?.Value == _snapshot[i].name && c?.Expression?.Value == _snapshot[i].expr;
            }
            if (same) return;

            _snapshot.Clear();
            _defs.Clear();
            for (int i = 0; i < n; i++)
            {
                var c = list[i];
                string name = c?.Name?.Value?.Trim() ?? "", expr = c?.Expression?.Value?.Trim() ?? "";
                _snapshot.Add((c?.Name?.Value, c?.Expression?.Value));
                if (!IsIdentifier(name)) { Warn($"Named condition \"{name}\" ignored: use letters, digits and _ only, starting with a letter."); continue; }
                if (Reserved.Contains(name)) { Warn($"Named condition \"{name}\" ignored: it is the name of a built-in value."); continue; }
                if (string.IsNullOrEmpty(expr)) { Warn($"Named condition \"{name}\" ignored: its expression is empty."); continue; }
                if (_defs.ContainsKey(name)) { Warn($"Named condition \"{name}\" is defined twice; the first one is used."); continue; }
                _defs[name] = expr;
            }
            Version++;
        }

        // The condition with every named condition replaced. error is set (and null returned) when
        // the names refer to each other in a loop or nest too deep.
        public static string Expand(string condition, out string error)
        {
            error = null;
            if (_defs.Count == 0 || string.IsNullOrEmpty(condition)) return condition;
            var sb = new StringBuilder(condition.Length + 64);
            return ExpandInto(condition, sb, new Stack<string>(), ref error) ? sb.ToString() : null;
        }

        private static bool ExpandInto(string text, StringBuilder sb, Stack<string> chain, ref string error)
        {
            int i = 0;
            while (i < text.Length)
            {
                char ch = text[i];
                if (ch == '"')
                {
                    // Copy a string literal untouched, honouring \" escapes.
                    int j = i + 1;
                    while (j < text.Length && text[j] != '"') j += text[j] == '\\' ? 2 : 1;
                    j = Math.Min(j + 1, text.Length);
                    sb.Append(text, i, j - i);
                    i = j;
                    continue;
                }
                if (char.IsLetter(ch) || ch == '_')
                {
                    int j = i + 1;
                    while (j < text.Length && (char.IsLetterOrDigit(text[j]) || text[j] == '_')) j++;
                    string word = text.Substring(i, j - i);
                    bool memberAccess = i > 0 && text[i - 1] == '.';
                    int k = j;
                    while (k < text.Length && char.IsWhiteSpace(text[k])) k++;
                    bool call = k < text.Length && text[k] == '(';

                    if (!memberAccess && !call && _defs.TryGetValue(word, out var expr))
                    {
                        if (chain.Contains(word))
                        {
                            error = $"named condition loop: {string.Join(" -> ", chain.Reverse())} -> {word}";
                            return false;
                        }
                        if (chain.Count >= MaxDepth)
                        {
                            error = $"named conditions nested deeper than {MaxDepth} levels at {word}";
                            return false;
                        }
                        chain.Push(word);
                        sb.Append('(');
                        if (!ExpandInto(expr, sb, chain, ref error)) return false;
                        sb.Append(')');
                        chain.Pop();
                    }
                    else sb.Append(word);
                    i = j;
                    continue;
                }
                sb.Append(ch);
                i++;
            }
            return true;
        }

        private static bool IsIdentifier(string s)
        {
            if (string.IsNullOrEmpty(s) || !char.IsLetter(s[0])) return false;
            foreach (var c in s) if (!char.IsLetterOrDigit(c) && c != '_') return false;
            return true;
        }

        private static void Warn(string msg)
        {
            if (_warned.Add(msg)) DebugWindow.LogError("[CombatAgent] " + msg);
        }
    }
}
