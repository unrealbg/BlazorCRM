namespace Crm.UI.Components
{
    /// <summary>Shows an amount in its own currency, not in that of the server's culture.</summary>
    public static class Money
    {
        public static string Format(decimal amount, string? currency) => Format(currency, $"{amount:N0}");

        /// <summary>For places without room for all digits, such as chart labels.</summary>
        public static string Short(decimal amount, string? currency) => Format(currency, amount switch
        {
            >= 1_000_000 => $"{amount / 1_000_000:0.#}M",
            >= 1_000 => $"{amount / 1_000:0.#}K",
            _ => $"{amount:0}"
        });

        private static string Format(string? currency, string number) => currency?.Trim().ToUpperInvariant() switch
        {
            "USD" => $"${number}",
            "EUR" => $"€{number}",
            "GBP" => $"£{number}",
            null or "" => number,
            var code => $"{number} {code}"
        };
    }
}
