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

    public bool Favors(string original, string candidate, WordModel target, bool typing)
    {
        if (candidate.Length < (typing ? 5 : 1) || Contains(original))
            return false;

        string normalized = Normalize(candidate);
        int rank;
        if (target.ranks.TryGetValue(normalized, out rank))
        {
            if (typing)
                return rank <= 2500 && !prefixes.Contains(Normalize(original));
            return candidate.Length > 2 || rank <= (candidate.Length == 1 ? 500 : 1500);
        }

        if (typing || candidate.Length < 5 || !Available || !target.Available ||
            !normalized.All(letter => InAlphabet(letter, target.language) || letter == '\''))
            return false;

        double candidateScore = target.Score(normalized);
        return candidateScore >= -3.35 && candidateScore - Score(Normalize(original)) >= 1.25;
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



