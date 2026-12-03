using System.Buffers;
using System.Text;
using WhereLib.Enums;
using WhereLib.Models;

namespace WhereLib.Services;

/// <summary>
/// Applies typed filters and text searches to a source sequence without modifying it.
/// </summary>
public static class WhereEngine
{
    /// <summary>
    /// Filters items and then searches the surviving items. Filter conditions are combined with AND
    /// by default; search conditions are combined with OR by default. The operator on each rule joins
    /// that rule to the next rule, so the final rule's operator is intentionally ignored.
    /// Filter and search results are combined with AND.
    /// </summary>
    /// <typeparam name="TItem">The source item type.</typeparam>
    /// <typeparam name="TFilterParameter">Enum identifying filterable properties.</typeparam>
    /// <typeparam name="TSearchParameter">Enum identifying searchable properties.</typeparam>
    /// <typeparam name="TFilterRule">Concrete filter rule type used by the consumer.</typeparam>
    /// <typeparam name="TSearchRule">Concrete search rule type used by the consumer.</typeparam>
    /// <param name="source">Source items, normally already sorted.</param>
    /// <param name="filterRules">Optional ordered filter rules.</param>
    /// <param name="filterMatcher">Returns whether an item matches one filter rule.</param>
    /// <param name="searchRules">Optional ordered search rules.</param>
    /// <param name="searchValueSelector">Returns the text value for a search rule.</param>
    /// <param name="searchOptions">Options controlling all text matching.</param>
    /// <param name="cancellationToken">Cancels the operation while iterating the source.</param>
    /// <returns>Matching items in their original source order.</returns>
    public static IReadOnlyList<TItem> Apply<TItem, TFilterParameter, TSearchParameter, TFilterRule, TSearchRule>(
        this IEnumerable<TItem> source,
        IEnumerable<TFilterRule>? filterRules,
        Func<TItem, TFilterRule, bool> filterMatcher,
        IEnumerable<TSearchRule>? searchRules,
        Func<TItem, TSearchRule, string?> searchValueSelector,
        SearchOptions? searchOptions = null, CancellationToken cancellationToken = default)
        where TFilterParameter : struct, Enum
        where TSearchParameter : struct, Enum
        where TFilterRule : FilterRule<TFilterParameter>
        where TSearchRule : SearchRule<TSearchParameter>
    {
        ArgumentNullException.ThrowIfNull(searchValueSelector);

        return source.ApplyMany<TItem, TFilterParameter, TSearchParameter, TFilterRule, TSearchRule>
            (filterRules,filterMatcher,searchRules,(item, rule) => [searchValueSelector(item, rule)], searchOptions, cancellationToken);
    }

    /// <summary>
    /// Filters items and searches one or more text values for each search rule.
    /// A search rule matches when at least one selected text value satisfies its query.
    /// This supports items such as messages that own multiple searchable statuses or labels.
    /// Logical operator and filter behavior are identical to <see cref="Apply{TItem, TFilterParameter, TSearchParameter, TFilterRule, TSearchRule}"/>.
    /// </summary>
    /// <typeparam name="TItem">The source item type.</typeparam>
    /// <typeparam name="TFilterParameter">Enum identifying filterable properties.</typeparam>
    /// <typeparam name="TSearchParameter">Enum identifying searchable properties.</typeparam>
    /// <typeparam name="TFilterRule">Concrete filter rule type used by the consumer.</typeparam>
    /// <typeparam name="TSearchRule">Concrete search rule type used by the consumer.</typeparam>
    /// <param name="source">Source items, normally already sorted.</param>
    /// <param name="filterRules">Optional ordered filter rules.</param>
    /// <param name="filterMatcher">Returns whether an item matches one filter rule.</param>
    /// <param name="searchRules">Optional ordered search rules.</param>
    /// <param name="searchValuesSelector">Returns all text values checked by one search rule.</param>
    /// <param name="searchOptions">Options controlling all text matching.</param>
    /// <param name="cancellationToken">Cancels the operation while iterating the source.</param>
    /// <returns>Matching items in their original source order.</returns>
    public static IReadOnlyList<TItem> ApplyMany<TItem, TFilterParameter, TSearchParameter, TFilterRule, TSearchRule>(
        this IEnumerable<TItem> source,
        IEnumerable<TFilterRule>? filterRules,
        Func<TItem, TFilterRule, bool> filterMatcher,
        IEnumerable<TSearchRule>? searchRules,
        Func<TItem, TSearchRule, IEnumerable<string?>?> searchValuesSelector,
        SearchOptions? searchOptions = null, CancellationToken cancellationToken = default)
        where TFilterParameter : struct, Enum
        where TSearchParameter : struct, Enum
        where TFilterRule : FilterRule<TFilterParameter>
        where TSearchRule : SearchRule<TSearchParameter>
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(filterMatcher);
        ArgumentNullException.ThrowIfNull(searchValuesSelector);

        TFilterRule[] filters = filterRules?.ToArray() ?? [];
        TSearchRule[] searches = searchRules?.Where(rule => !string.IsNullOrWhiteSpace(rule.SearchText)).ToArray() ?? [];
        SearchOptions options = searchOptions ?? new SearchOptions();
        List<TItem> result = [];
        int scanned = 0;

        foreach (TItem item in source)
        {
            if ((++scanned & 0x3FF) == 0) cancellationToken.ThrowIfCancellationRequested();

            bool passesFilters = filters.Evaluate<TFilterRule, TFilterParameter>(rule => filterMatcher(item, rule), LogicalOperator.And);
            
            if (!passesFilters) continue;
            if (searches.Length > 0 && !searches.Evaluate<TSearchRule, TSearchParameter>(
                rule => searchValuesSelector(item, rule)?.Any(candidate => options.IsMatch(candidate, rule.SearchText!)) == true,
                LogicalOperator.Or)) continue;

            result.Add(item);
        }

        cancellationToken.ThrowIfCancellationRequested();

        return result;
    }

    /// <summary>
    /// Applies the current filter and search rules by compacting the supplied owned array in place.
    /// The returned segment references the matching prefix; no second item collection is allocated.
    /// </summary>
    public static ArraySegment<TItem> ApplyManyInPlace<TItem, TFilterParameter, TSearchParameter, TFilterRule, TSearchRule>(
        TItem[] source,
        IEnumerable<TFilterRule>? filterRules,
        Func<TItem, TFilterRule, bool> filterMatcher,
        IEnumerable<TSearchRule>? searchRules,
        Func<TItem, TSearchRule, IEnumerable<string?>?> searchValuesSelector,
        SearchOptions? searchOptions = null,
        CancellationToken cancellationToken = default)
        where TFilterParameter : struct, Enum
        where TSearchParameter : struct, Enum
        where TFilterRule : FilterRule<TFilterParameter>
        where TSearchRule : SearchRule<TSearchParameter>
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(filterMatcher);
        ArgumentNullException.ThrowIfNull(searchValuesSelector);

        TFilterRule[] filters = filterRules?.ToArray() ?? [];
        TSearchRule[] searches = searchRules?.Where(rule => !string.IsNullOrWhiteSpace(rule.SearchText)).ToArray() ?? [];
        SearchOptions options = searchOptions ?? new SearchOptions();
        int writeIndex = 0;

        for (int readIndex = 0; readIndex < source.Length; readIndex++)
        {
            if ((readIndex & 0x3FF) == 0) cancellationToken.ThrowIfCancellationRequested();

            TItem item = source[readIndex];

            if (!filters.Evaluate<TFilterRule, TFilterParameter>(rule => filterMatcher(item, rule), LogicalOperator.And)) continue;
            if (searches.Length > 0 && !searches.Evaluate<TSearchRule, TSearchParameter>(
                rule => searchValuesSelector(item, rule)?.Any(candidate => options.IsMatch(candidate, rule.SearchText!)) == true,
                LogicalOperator.Or)) continue;

            source[writeIndex++] = item;
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (writeIndex < source.Length) Array.Clear(source, writeIndex, source.Length - writeIndex);

        return new ArraySegment<TItem>(source, 0, writeIndex);
    }
    
    private static bool Evaluate<TRule, TParameter>(
        this IReadOnlyList<TRule> rules,
        Func<TRule, bool> matcher,
        LogicalOperator defaultOperator)
        where TRule : WhereRule<TParameter>
        where TParameter : struct, Enum
    {
        if (rules.Count == 0) return true;

        bool result = matcher(rules[0]);

        for (int index = 0; index < rules.Count - 1; index++)
        {
            LogicalOperator @operator = rules[index].Operator ?? defaultOperator;

            if (@operator == LogicalOperator.And ? !result : result) continue;

            bool next = matcher(rules[index + 1]);
            result = @operator == LogicalOperator.And ? result && next : result || next;
        }

        return result;
    }

    /// <summary>
    /// Matches a candidate string against a query using the supplied search options.
    /// </summary>
    public static bool IsMatch(this SearchOptions options, string? candidate, string query)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(query);

        if (candidate is null) return false;

        StringComparison comparison = options.IsCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        return options.Mode switch
        {
            SearchMode.Contains when options.IsStrict => string.Equals(candidate, query, comparison),
            SearchMode.Contains => candidate.Contains(query, comparison),
            SearchMode.Levenshtein => MatchesLevenshtein(
                candidate, query, options.MaxLevenshteinDistance, options.IsStrict, ignoreCase: !options.IsCaseSensitive),
            _ => throw new ArgumentOutOfRangeException(nameof(options.Mode), options.Mode, "Unsupported search mode.")
        };
    }

    private static bool MatchesLevenshtein(string candidate, string query, int maxDistance, bool strict, bool ignoreCase)
    {
        Rune[] candidateBuffer = ArrayPool<Rune>.Shared.Rent(Math.Max(1, candidate.Length));
        Rune[] queryBuffer = ArrayPool<Rune>.Shared.Rent(Math.Max(1, query.Length));

        try
        {
            int candidateLength = CopyRunes(candidate, candidateBuffer, ignoreCase);
            int queryLength = CopyRunes(query, queryBuffer, ignoreCase);
            ReadOnlySpan<Rune> candidateRunes = candidateBuffer.AsSpan(0, candidateLength);
            ReadOnlySpan<Rune> queryRunes = queryBuffer.AsSpan(0, queryLength);

            if (strict) return LevenshteinDistance(queryRunes, candidateRunes, maxDistance) <= maxDistance;
            if (queryLength == 0) return true;
            if (candidateLength == 0) return false;

            int minimumLength = Math.Max(1, queryLength - maxDistance);

            if (candidateLength < minimumLength) return false;

            int bufferLength = queryLength + 1;
            int[] previous = ArrayPool<int>.Shared.Rent(bufferLength);
            int[] current = ArrayPool<int>.Shared.Rent(bufferLength);

            try
            {
                previous.AsSpan(0, bufferLength).Clear();
                current.AsSpan(0, bufferLength).Clear();

                for (int queryIndex = 0; queryIndex <= queryLength; queryIndex++) previous[queryIndex] = queryIndex;
                for (int candidateIndex = 0; candidateIndex < candidateLength; candidateIndex++)
                {
                    current[0] = 0;

                    for (int queryIndex = 1; queryIndex <= queryLength; queryIndex++)
                    {
                        int substitutionCost = candidateRunes[candidateIndex] == queryRunes[queryIndex - 1] ? 0 : 1;
                        current[queryIndex] = Math.Min(
                            Math.Min(current[queryIndex - 1] + 1, previous[queryIndex] + 1),
                            previous[queryIndex - 1] + substitutionCost);
                    }

                    if (candidateIndex + 1 >= minimumLength && current[queryLength] <= maxDistance) return true;

                    (previous, current) = (current, previous);
                }

                return false;
            }
            finally
            {
                ArrayPool<int>.Shared.Return(previous);
                ArrayPool<int>.Shared.Return(current);
            }
        }
        finally
        {
            ArrayPool<Rune>.Shared.Return(candidateBuffer);
            ArrayPool<Rune>.Shared.Return(queryBuffer);
        }
    }

    private static int CopyRunes(string value, Span<Rune> destination, bool ignoreCase)
    {
        int count = 0;

        foreach (Rune rune in value.EnumerateRunes()) destination[count++] = ignoreCase ? Rune.ToUpperInvariant(rune) : rune;

        return count;
    }

    private static int LevenshteinDistance(ReadOnlySpan<Rune> left, ReadOnlySpan<Rune> right, int limit)
    {
        if (Math.Abs(left.Length - right.Length) > limit) return limit + 1;
        if (left.Length > right.Length)
        {
            ReadOnlySpan<Rune> temporary = left;
            left = right;
            right = temporary;
        }

        int bufferLength = left.Length + 1;
        int[] previous = ArrayPool<int>.Shared.Rent(bufferLength);
        int[] current = ArrayPool<int>.Shared.Rent(bufferLength);

        try
        {
            previous.AsSpan(0, bufferLength).Clear();
            current.AsSpan(0, bufferLength).Clear();

            for (int index = 0; index <= left.Length; index++) previous[index] = index;
            for (int rightIndex = 1; rightIndex <= right.Length; rightIndex++)
            {
                int from = Math.Max(1, rightIndex - limit);
                int to = Math.Min(left.Length, rightIndex + limit);
                current[0] = rightIndex;

                if (from > 1) current[from - 1] = limit + 1;

                for (int leftIndex = from; leftIndex <= to; leftIndex++)
                {
                    int substitutionCost = left[leftIndex - 1] == right[rightIndex - 1] ? 0 : 1;
                    current[leftIndex] = Math.Min(
                        Math.Min(current[leftIndex - 1] + 1, previous[leftIndex] + 1),
                        previous[leftIndex - 1] + substitutionCost);
                }

                if (to < left.Length) current[to + 1] = limit + 1;

                (previous, current) = (current, previous);
            }

            return previous[left.Length];
        }
        finally
        {
            ArrayPool<int>.Shared.Return(previous);
            ArrayPool<int>.Shared.Return(current);
        }
    }
}
