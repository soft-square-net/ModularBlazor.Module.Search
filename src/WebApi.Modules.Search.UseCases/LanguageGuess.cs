namespace soft.square.net.WebApi.Modules.Search.UseCases;

/// <summary>Arabic or English, from the letters of a text (the languages the module analyses).</summary>
public static class LanguageGuess
{
    public static string Of(string text)
    {
        var letters = text.Where(char.IsLetter).Take(500).ToList();
        return letters.Count(c => c is >= '؀' and <= 'ۿ') * 2 > letters.Count ? "ar" : "en";
    }
}
