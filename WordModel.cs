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

    private volatile Func<string,bool> spelling;
    private int loading;
    internal volatile bool Failed=false;
    internal bool Ready { get { return spelling!=null; } }
    public void Warm()
    {
        if(System.Threading.Interlocked.Exchange(ref loading,1)!=0) return;
#if REPLAY
        spelling=Lexicon.Load(language);
#else
        System.Threading.ThreadPool.QueueUserWorkItem(delegate {
            try { spelling=Lexicon.Load(language); }
            catch(Exception) { Failed=true; }
        });
#endif
    }

    // Only consult Hunspell for complete tokens. The hot prefix path uses ranks.
    internal bool Recognizes(string text)
    {
        if(Contains(text)) return true;
        var check=spelling;
        if(check==null || text.Length<4 || text.Length>32) return false;
        string value=Normalize(text).ToLowerInvariant();
        if(!value.All(c=>InAlphabet(c,language) || c=='\'')) return false;
        return check(value) || (text!=value && check(text));
    }

    internal bool Plausible(string text)
    {
        string s=Normalize(text).ToLowerInvariant();
        return s.Length>=5 && s.Length<=24 && s.All(c=>InAlphabet(c,language)) && Score(s)>=-3.25;
    }

    internal bool StrongerThan(string original,string candidate,WordModel target,double margin)
    {
        return Available && target.Available && !Recognizes(original) && !CanStartWord(original) &&
            target.Plausible(candidate) && target.Score(candidate)-Score(original)>=margin;
    }

    public bool InTop(string text,int limit)
    {
        int rank;
        return ranks.TryGetValue(Normalize(text),out rank) && rank<=limit;
    }
    public bool IsFrequent(string text)
    {
        return InTop(text,100);
    }

    public bool CanStartWord(string text)
    {
        return Contains(text) || prefixes.Contains(Normalize(text));
    }

    public bool Favors(string original, string candidate, WordModel target, bool typing, bool firstWord = false)
    {
        // At the start of input, wait for a delimiter and require stronger evidence.
        if (firstWord && (typing || candidate.Length < 4))
            return false;
        if (candidate.Length < (typing ? 5 : 1) || Contains(original))
            return false;

        if (!typing && Recognizes(original)) return false;
        string normalized = Normalize(candidate);
        int rank;
        if (target.ranks.TryGetValue(normalized, out rank))
        {
            if (typing || firstWord) {
                if (prefixes.Contains(Normalize(original))) return false;
                if (rank <= (firstWord && candidate.Length >= 5 ? 15000 : 2500)) return true;
                // Rare but exact dictionary matches need independent evidence at a boundary.
                if (typing || !firstWord || candidate.Length < 5 ||
                    !Available || NearCommonWord(original)) return false;
                double quality = target.Score(normalized);
                return quality >= -3.35 && quality - Score(Normalize(original)) >= 1.7;
            }
            return candidate.Length > 2 || rank <= (candidate.Length == 1 ? 500 : 1500);
        }

        if (!typing && candidate.Length>=4 && !CanStartWord(original) && target.Recognizes(candidate) &&
            !NearCommonWord(original) && target.Score(candidate)-Score(original)>=0.9) return true;
        if(firstWord && !typing && candidate.Length>=6 && !NearCommonWord(original) &&
            StrongerThan(original,candidate,target,2.45)) return true;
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
