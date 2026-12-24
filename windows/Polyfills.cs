// Compiler-feature polyfills so C# 12 records / init-only setters / required members compile on
// .NET Framework 4.8 (the Windows 7 build). Compiled ONLY for net48 (see the .csproj Compile Include),
// and guarded again here so it is inert if ever pulled into the .NET 8 build.
#if NETFRAMEWORK
using System;
using System.ComponentModel;

namespace System.Runtime.CompilerServices
{
    // Enables `init` accessors and positional/`with` records.
    [EditorBrowsable(EditorBrowsableState.Never)]
    internal static class IsExternalInit { }

    // Enables `required` members.
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Field | AttributeTargets.Property,
        AllowMultiple = false, Inherited = false)]
    internal sealed class RequiredMemberAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.All, AllowMultiple = true, Inherited = false)]
    internal sealed class CompilerFeatureRequiredAttribute : Attribute
    {
        public CompilerFeatureRequiredAttribute(string featureName) => FeatureName = featureName;
        public string FeatureName { get; }
        public bool IsOptional { get; init; }
        public const string RefStructs = nameof(RefStructs);
        public const string RequiredMembers = nameof(RequiredMembers);
    }
}

namespace System.Diagnostics.CodeAnalysis
{
    // Lets a constructor declare it sets all required members.
    [AttributeUsage(AttributeTargets.Constructor, AllowMultiple = false, Inherited = false)]
    internal sealed class SetsRequiredMembersAttribute : Attribute { }
}

namespace System.Runtime.Versioning
{
    // Platform-guard attribute used on the Windows-only driver types; a no-op marker on old frameworks.
    [AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Constructor
        | AttributeTargets.Enum | AttributeTargets.Event | AttributeTargets.Field | AttributeTargets.Interface
        | AttributeTargets.Method | AttributeTargets.Module | AttributeTargets.Property | AttributeTargets.Struct,
        AllowMultiple = true, Inherited = false)]
    internal sealed class SupportedOSPlatformAttribute : Attribute
    {
        public SupportedOSPlatformAttribute(string platformName) => PlatformName = platformName;
        public string PlatformName { get; }
    }
}

namespace System
{
    // Minimal Index/Range so the `x[..^5]` slice syntax compiles on .NET Framework 4.6.
    internal readonly struct Index : IEquatable<Index>
    {
        private readonly int _value;
        public Index(int value, bool fromEnd = false)
        {
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value), "Non-negative number required.");
            _value = fromEnd ? ~value : value;
        }
        public static Index Start => new Index(0, false);
        public static Index End => new Index(0, true);
        public static Index FromStart(int value) => new Index(value, false);
        public static Index FromEnd(int value) => new Index(value, true);
        public int Value => _value < 0 ? ~_value : _value;
        public bool IsFromEnd => _value < 0;
        public int GetOffset(int length) => IsFromEnd ? length - (~_value) : _value;
        public static implicit operator Index(int value) => new Index(value);
        public bool Equals(Index other) => _value == other._value;
        public override bool Equals(object obj) => obj is Index i && _value == i._value;
        public override int GetHashCode() => _value;
    }

    internal readonly struct Range : IEquatable<Range>
    {
        public Index Start { get; }
        public Index End { get; }
        public Range(Index start, Index end) { Start = start; End = end; }
        public static Range StartAt(Index start) => new Range(start, Index.End);
        public static Range EndAt(Index end) => new Range(Index.Start, end);
        public static Range All => new Range(Index.Start, Index.End);
        public (int Offset, int Length) GetOffsetAndLength(int length)
        {
            int start = Start.GetOffset(length);
            int end = End.GetOffset(length);
            return (start, end - start);
        }
        public bool Equals(Range other) => Start.Equals(other.Start) && End.Equals(other.End);
        public override bool Equals(object obj) => obj is Range r && Equals(r);
        public override int GetHashCode() => (Start.GetHashCode() * 31) + End.GetHashCode();
    }
}
#endif
