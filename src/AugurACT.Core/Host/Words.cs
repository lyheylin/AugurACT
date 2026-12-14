namespace AugurACT.Core.Host
{
    // Wording for messages to the user.
    public static class Words
    {
        // "1 encounter", "3 encounters".
        public static string Count(int count, string word) => $"{count} {(count == 1 ? word : word + "s")}";
    }
}
