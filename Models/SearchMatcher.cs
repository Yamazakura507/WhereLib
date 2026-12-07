using WhereLib.Interfaces;
using WhereLib.Services;

namespace WhereLib.Models
{
    internal readonly struct SearchMatcher<TItem, TRule, TParameter>(
        TItem item,
        SearchOptions options,
        Func<TItem, TRule, string?>? single,
        Func<TItem, TRule, IEnumerable<string?>?>? many) : IRuleMatcher<TRule>
        where TRule : SearchRule<TParameter>
        where TParameter : struct, Enum
    {
        public bool Matches(TRule rule)
        {
            string query = rule.SearchText!;

            if (single is not null) return options.IsMatch(single(item, rule), query);

            IEnumerable<string?>? values = many!(item, rule);

            if (values is null) return false;

            if (values is string[] array)
            {
                foreach (string? candidate in array)
                {
                    if (options.IsMatch(candidate, query)) return true;
                }

                return false;
            }

            if (values is IReadOnlyList<string?> list)
            {
                for (int index = 0; index < list.Count; index++)
                {
                    if (options.IsMatch(list[index], query)) return true;
                }

                return false;
            }

            foreach (string? candidate in values)
            {
                if (options.IsMatch(candidate, query)) return true;
            }

            return false;
        }
    }
}
