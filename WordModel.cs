using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

internal sealed class WordModel
{
    private readonly Dictionary<string, int> ranks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> prefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<int, double> pairs = new Dictionary<int, double>();
    private readonly Dictionary<char, double> contexts = new Dictionary<char, double>();
    private readonly string language;

    public WordModel(string language)
    {
        this.language = language;
        var file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "words", language + ".txt");
        if (!File.Exists(file))
            return;

        int rank = 0;
        foreach (string line in File.ReadLines(file))
        {
            int separator = line.IndexOf(' ');
            if (separator < 1)
                continue;
            rank++;
            string word = Normalize(line.Substring(0, separator));
            if (!word.All(letter => InAlphabet(letter, language) || letter == '\'') || ranks.ContainsKey(word))
                continue;
            ranks.Add(word, rank);
            if (rank <= 15000)
                Learn(word, 1.0 / Math.Sqrt(rank));
            if (rank <= 15000)
                for (int length = 3; length < word.Length; length++)
                    prefixes.Add(word.Substring(0, length));
        }
    }

    public bool Available { get { return ranks.Count > 0; } }

    public bool Contains(string word)
    {
        if (word.Length == 1 && language == "en")
            return word.Equals("a", StringComparison.OrdinalIgnoreCase) || word.Equals("i", StringComparison.OrdinalIgnoreCase);
        return ranks.ContainsKey(Normalize(word));
    }

    public bool IsFrequent(string text)
    {
        int rank;
        return ranks.TryGetValue(Normalize(text), out rank) && rank <= 100;
    }

    public bool CanStartWord(string text)
    {
        return Contains(text) || prefixes.Contains(Normalize(text));
    }

    public bool Favors(string original, string candidate, WordModel target, bool typing, bool firstWord = false)
    {
        // At the start of input, wait for a delimiter and require a common dictionary match.
        if (firstWord && (typing || candidate.Length < 4))
            return false;
        if (candidate.Length < (typing ? 5 : 1) || Contains(original))
            return false;

        string normalized = Normalize(candidate);
        int rank;
        if (target.ranks.TryGetValue(normalized, out rank))
        {
            if (typing || firstWord) {
                if (prefixes.Contains(Normalize(original))) return false;
                if (rank <= (firstWord && candidate.Length >= 5 ? 15000 : 2500)) return true;
                // Rare but exact dictionary matches need independent evidence at a boundary.
                if (typing || !firstWord || language != "en" || candidate.Length < 7 ||
                    !Available || NearCommonWord(original) || !original.All(Char.IsLetter)) return false;
                double quality = target.Score(normalized);
                return quality >= -3.35 && quality - Score(Normalize(original)) >= 1.7;
            }
            return candidate.Length > 2 || rank <= (candidate.Length == 1 ? 500 : 1500);
        }

        if (firstWord || typing || candidate.Length < 5 || !Available || !target.Available ||
            !normalized.All(letter => InAlphabet(letter, target.language) || letter == '\''))
            return false;

        double candidateScore = target.Score(normalized);
        return candidateScore >= -3.35 && candidateScore - Score(Normalize(original)) >= 1.25;
    }

    // A transposition or extra letter is weak evidence for a layout change.
    public bool NearCommonWord(string text)
    {
        if (text.Length < 5 || text.Length > 24) return false;
        for (int i = 0; i < text.Length; i++) {
            int rank;
            if (ranks.TryGetValue(text.Remove(i, 1), out rank) && rank <= 15000) return true;
            if (i + 1 == text.Length) break;
            var swapped = text.Substring(0, i) + text[i+1] + text[i] + text.Substring(i+2);
            if (ranks.TryGetValue(swapped, out rank) && rank <= 15000) return true;
        }
        return false;
    }

    private void Learn(string word, double weight)
    {
        char previous = '\0';
        foreach (char next in word + '\0')
        {
            int pair = (previous << 16) | next;
            double pairCount, contextCount;
            pairs.TryGetValue(pair, out pairCount);
            contexts.TryGetValue(previous, out contextCount);
            pairs[pair] = pairCount + weight;
            contexts[previous] = contextCount + weight;
            previous = next;
        }
    }

    private double Score(string word)
    {
        double score = 0;
        char previous = '\0';
        foreach (char next in word.ToLowerInvariant() + '\0')
        {
            double pairCount, contextCount;
            pairs.TryGetValue((previous << 16) | next, out pairCount);
            contexts.TryGetValue(previous, out contextCount);
            score += Math.Log((pairCount + 0.005) / (contextCount + 1.0));
            previous = next;
        }
        return score / (word.Length + 1);
    }

    private static bool InAlphabet(char letter, string language)
    {
        if (language == "en")
            return letter >= 'a' && letter <= 'z';
        if (language == "ru")
            return (letter >= 'а' && letter <= 'я') || letter == 'ё';
        return ((letter >= 'а' && letter <= 'я') && letter != 'ъ' && letter != 'ы' && letter != 'э') ||
            letter == 'і' || letter == 'ї' || letter == 'є' || letter == 'ґ';
    }

    private static string Normalize(string word)
    {
        return word.Replace('\u2019', '\'').Replace('\u02bc', '\'');
    }
}
