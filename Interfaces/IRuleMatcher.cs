namespace WhereLib.Interfaces
{
    internal interface IRuleMatcher<in TRule>
    {
        bool Matches(TRule rule);
    }
}
