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
#endif
