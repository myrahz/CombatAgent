using ExileCore2;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Dynamic.Core;
using System.Linq.Dynamic.Core.CustomTypeProviders;
using System.Reflection;

namespace CombatAgent.Core.Combat.Rules
{
    public static class RuleCompiler
    {
        // One ParsingConfig per T — cached so we don't allocate on every expression compile.
        // AllowedTypeProvider whitelists T so Dynamic LINQ allows instance method calls on it.
        private static readonly ConcurrentDictionary<Type, ParsingConfig> _configCache = new();

        public static Func<T, bool> Compile<T>(string expression, out string error)
        {
            if (string.IsNullOrWhiteSpace(expression))
            {
                error = null;
                return _ => false;
            }

            try
            {
                var config = _configCache.GetOrAdd(typeof(T), CreateConfig);
                var lambda = DynamicExpressionParser.ParseLambda<T, bool>(
                    config, createParameterCtor: false, expression.Trim());
                error = null;
                return lambda.Compile();
            }
            catch (Exception ex)
            {
                error = ex.Message;
                DebugWindow.LogError($"[RuleCompiler] Failed to compile \"{expression}\": {ex.Message}");
                return null;
            }
        }

        private static ParsingConfig CreateConfig(Type type) => new()
        {
            AllowNewToEvaluateAnyType = false,
            ResolveTypesBySimpleName = true,
            CustomTypeProvider = new AllowedTypeProvider(type),
        };

        // Whitelists a single type so Dynamic LINQ permits calling its public methods.
        // ParsingConfig.CustomTypeProvider expects IDynamicLinkCustomTypeProvider (old interface, typo "Link").
        private sealed class AllowedTypeProvider : IDynamicLinkCustomTypeProvider
        {
            private readonly HashSet<Type> _types;

            public AllowedTypeProvider(Type type) => _types = new HashSet<Type> { type };

            public HashSet<Type> GetCustomTypes() => _types;

            public Dictionary<Type, List<MethodInfo>> GetExtensionMethods() =>
                new Dictionary<Type, List<MethodInfo>>();

            public Type ResolveType(string typeName) => null;

            public Type ResolveTypeBySimpleName(string typeName) =>
                _types.FirstOrDefault(t => t.Name == typeName);
        }
    }
}
