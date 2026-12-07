using WhereLib.Interfaces;

namespace WhereLib.Models
{
    internal readonly struct FilterMatcher<TItem, TRule>(TItem item, Func<TItem, TRule, bool> matcher) : IRuleMatcher<TRule>
    {
        public bool Matches(TRule rule) => matcher(item, rule);
    }
}
