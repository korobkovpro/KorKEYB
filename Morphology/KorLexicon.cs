using System;
using System.IO;
using WeCantSpell.Hunspell;

public static class KorLexicon
{
    public static Func<string,bool> Load(Stream dictionary, Stream affixes)
    {
        var words = WordList.CreateFromStreams(dictionary, affixes);
        return word => words.Check(word);
    }
}
