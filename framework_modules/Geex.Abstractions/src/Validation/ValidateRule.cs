using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Geex.Validation
{
    public class ValidateRule<T> : ValidateRule
    {
        public Func<T, bool> Predicate { get; }

        protected internal ValidateRule(string ruleKey, Func<T, bool> predicate)
        {
            RuleKey = ruleKey;
            Predicate = predicate;
        }

        private static readonly ConcurrentDictionary<string, ValidateRule<T>> Rules = new();

        public static ValidateRule<T> Create(Func<T, bool> predicate, string validatorName, params object[] parameters)
        {
            var key = GenerateRuleKey(validatorName, parameters);
            var rule = Rules.GetOrAdd(key, _ => new ValidateRule<T>(key, predicate));
            // Generic factories share a public key across CLR types. Resolve that key against each actual input.
            if (!Factories.TryGetValue(validatorName, out var factory) || !factory.IsGenericMethodDefinition)
                _cache.TryAdd(key, rule);
            return rule;
        }

        public ValidationResult Validate(T value)
        {
            try
            {
                var isValid = Predicate(value);
                if (isValid)
                {
                    return ValidationResult.Success;
                }

                return Failure(value);
            }
            catch (Exception ex)
            {
                return new ValidationResult($"Validation error in rule '{RuleKey}': {ex.Message}", new[] { RuleKey });
            }
        }

        public static ValidateRule<T> operator &(ValidateRule<T> first, ValidateRule<T> second)
        {
            if (first == null) throw new ArgumentNullException(nameof(first));
            if (second == null) throw new ArgumentNullException(nameof(second));

            // Use a more structured approach with parentheses
            var ruleKey = $"And({first.RuleKey},{second.RuleKey})";
            return Rules.GetOrAdd(ruleKey, _ => new ValidateRule<T>(ruleKey, value => first.Predicate(value) && second.Predicate(value)));
        }

        public static ValidateRule<T> operator |(ValidateRule<T> first, ValidateRule<T> second)
        {
            if (first == null) throw new ArgumentNullException(nameof(first));
            if (second == null) throw new ArgumentNullException(nameof(second));

            // Use a more structured approach with parentheses
            var ruleKey = $"Or({first.RuleKey},{second.RuleKey})";
            return Rules.GetOrAdd(ruleKey, _ => new ValidateRule<T>(ruleKey, value => first.Predicate(value) || second.Predicate(value)));
        }

        /// <inheritdoc />
        public override ValidationResult Validate(object value)
        {
            // An explicitly cleared numeric input cannot be unboxed as T or treated as zero.
            return value is null && default(T) is not null ? Failure(null) : Validate((T)value);
        }

        private ValidationResult Failure(object? value)
        {
            var text = value?.ToString() ?? "null";
            if (text.Length > 50)
                text = text[..47] + "...";

            return new ValidationResult($"Validation failed for rule '{RuleKey}' with value '{text}'.", new[] { RuleKey });
        }
    }

    public abstract partial class ValidateRule
    {
        public const string ValidationErrorCode = "VALIDATION_ERROR";
        protected static readonly ConcurrentDictionary<string, ValidateRule> _cache = new();
        private static readonly ConcurrentDictionary<string, Regex> _regexCache = new();
        internal static readonly IReadOnlyDictionary<string, MethodInfo> Factories = typeof(ValidateRule)
            .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(method => typeof(ValidateRule).IsAssignableFrom(method.ReturnType))
            .ToDictionary(method => method.Name);

        internal static string GenerateRuleKey(string name, object[]? parameters) =>
            parameters is { Length: > 0 } ? name + "?" + string.Join("&", parameters.Select(p => p.ToJson())) : name;

        /// <inheritdoc />
        public override string ToString() => $"{nameof(ValidateRule)}/{this.RuleKey}";

        public string RuleKey { get; protected set; }
        protected static ValidateRule<T> CreateRule<T>(Func<T, bool> predicate, object[] parameters = default, [CallerMemberName] string callMemberName = default)
        {
            return ValidateRule<T>.Create(predicate, callMemberName, parameters: parameters);
        }

        public static ValidateRule Null = new ValidateRule<object>(string.Empty, _ => true);

        public abstract ValidationResult Validate(object value);

        internal static ValidateRule FromRuleKey(string ruleKey, Type? declaredType = null)
        {
            if (_cache.TryGetValue(ruleKey, out var cached) && (declaredType == null || !Factories.TryGetValue(ruleKey.Split('?')[0], out var existing) || !existing.IsGenericMethodDefinition))
                return cached;
            if (ruleKey.StartsWith("And(") || ruleKey.StartsWith("Or(")) return ReconstructCompositeRule(ruleKey);

            var parts = ruleKey.Split('?', 2);
            if (!Factories.TryGetValue(parts[0], out var factory))
                throw new ArgumentException($"Unknown ValidateRule factory '{parts[0]}'.");
            var parameters = factory.GetParameters();
            var arguments = parts.Length == 1 ? [] : parts[1].Split('&', Math.Max(1, parameters.Length));
            if (arguments.Length > parameters.Length)
                throw new ArgumentException($"ValidateRule.{factory.Name} accepts at most {parameters.Length} arguments.");
            if (parameters.Skip(arguments.Length).FirstOrDefault(p => !p.IsOptional) is { } missing)
                throw new ArgumentException($"ValidateRule.{factory.Name} requires '{missing.Name}'.");

            ValidateRule Create(MethodInfo method)
            {
                var inputs = method.GetParameters();
                var values = new object?[inputs.Length];
                for (var i = 0; i < inputs.Length; i++)
                {
                    var parameter = inputs[i];
                    try
                    {
                        values[i] = i < arguments.Length
                            ? arguments[i].ToObject(parameter.ParameterType) ?? throw new ArgumentException("Null argument.")
                            : parameter.DefaultValue;
                    }
                    catch (Exception error) when (error is System.Text.Json.JsonException or ArgumentException or NotSupportedException)
                    {
                        throw new ArgumentException($"ValidateRule.{method.Name} expects '{parameter.Name}' of type {parameter.ParameterType.Name}.", error);
                    }
                }
                try { return (ValidateRule)method.Invoke(null, values)!; }
                catch (TargetInvocationException error)
                {
                    throw new ArgumentException($"ValidateRule.{method.Name} rejected its arguments. {error.InnerException?.Message}", error);
                }
            }

            if (!factory.IsGenericMethodDefinition)
                return _cache.GetOrAdd(ruleKey, _ => Create(factory));

            // The key has bounds or list sizes, but no numeric type or collection element type.
            var input = factory.ReturnType.GenericTypeArguments[0];
            var sequence = input.IsGenericType && input.GetGenericTypeDefinition() == typeof(IEnumerable<>);
            Type ArgumentType(Type type) => !sequence ? type :
                type.GetInterfaces().Prepend(type).FirstOrDefault(i => i.IsGenericType &&
                    i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GenericTypeArguments[0]
                ?? throw new ArgumentException($"ValidateRule.{factory.Name} requires a sequence.");

            if (declaredType != null)
            {
                if (declaredType.IsGenericType && declaredType.GetGenericTypeDefinition() == typeof(HotChocolate.Optional<>))
                    declaredType = declaredType.GenericTypeArguments[0];
                var type = Nullable.GetUnderlyingType(declaredType) ?? declaredType;
                return Create(factory.MakeGenericMethod(ArgumentType(type)));
            }

            var closed = new ConcurrentDictionary<Type, ValidateRule>();
            return _cache.GetOrAdd(ruleKey, _ => new ValidateRule<object>(ruleKey, value =>
            {
                if (value == null && !sequence) return false;
                var rule = closed.GetOrAdd(value?.GetType() ?? typeof(object[]), type =>
                {
                    return Create(factory.MakeGenericMethod(ArgumentType(type)));
                });
                // 空列表和 null 的含义由具体列表规则区分, 此处保留原值.
                return rule.Validate(value!) == ValidationResult.Success;
            }));
        }

        private static ValidateRule ReconstructCompositeRule(string ruleKey)
        {
            var isAnd = ruleKey.StartsWith("And(");
            if (ruleKey.EndsWith(")"))
            {
                var (first, second) = SplitCompositeRuleKey(ruleKey[(isAnd ? 4 : 3)..^1]);
                if (first.Length > 0 && second.Length > 0)
                    return CreateDynamicCompositeRule(ruleKey, FromRuleKey(first), FromRuleKey(second), isAnd);
            }
            throw new ArgumentException("Invalid composite ValidateRule.");
        }

        private static (string firstKey, string secondKey) SplitCompositeRuleKey(string content)
        {
            // Split a string of format "ruleKey1,ruleKey2" handling nested parentheses correctly
            int nestingLevel = 0;
            int commaIndex = -1;

            for (int i = 0; i < content.Length; i++)
            {
                char c = content[i];
                if (c == '(')
                {
                    nestingLevel++;
                }
                else if (c == ')')
                {
                    nestingLevel--;
                }
                else if (c == ',' && nestingLevel == 0)
                {
                    commaIndex = i;
                    break;
                }
            }

            if (commaIndex > 0)
            {
                return (content.Substring(0, commaIndex), content.Substring(commaIndex + 1));
            }

            return (string.Empty, string.Empty);
        }

        private static ValidateRule CreateDynamicCompositeRule(string ruleKey, ValidateRule first, ValidateRule second, bool isAnd)
        {
            // Create a generic composite rule that can handle any type
            var rule = new DynamicCompositeRule(ruleKey, first, second, isAnd);
            _cache.TryAdd(ruleKey, rule);
            return rule;
        }
    }

    internal class DynamicCompositeRule : ValidateRule
    {
        private readonly ValidateRule _first;
        private readonly ValidateRule _second;
        private readonly bool _isAnd;

        public DynamicCompositeRule(string ruleKey, ValidateRule first, ValidateRule second, bool isAnd)
        {
            RuleKey = ruleKey;
            _first = first;
            _second = second;
            _isAnd = isAnd;
        }

        public override ValidationResult Validate(object value)
        {
            var firstResult = _first.Validate(value);
            var secondResult = _second.Validate(value);

            if (_isAnd)
            {
                // Both must succeed
                if (firstResult == ValidationResult.Success && secondResult == ValidationResult.Success)
                {
                    return ValidationResult.Success;
                }

                // Return the first error or combine both errors
                var errors = new List<string>();
                if (firstResult != ValidationResult.Success)
                    errors.AddRange(firstResult.MemberNames);
                if (secondResult != ValidationResult.Success)
                    errors.AddRange(secondResult.MemberNames);

                return new ValidationResult($"Validation failed for composite rule '{RuleKey}' with value '{value}'.", errors);
            }
            else
            {
                // At least one must succeed
                if (firstResult == ValidationResult.Success || secondResult == ValidationResult.Success)
                {
                    return ValidationResult.Success;
                }

                // Both failed
                var errors = new List<string>();
                if (firstResult != ValidationResult.Success)
                    errors.AddRange(firstResult.MemberNames);
                if (secondResult != ValidationResult.Success)
                    errors.AddRange(secondResult.MemberNames);

                return new ValidationResult($"Validation failed for composite rule '{RuleKey}' with value '{value}'.", errors);
            }
        }
    }
}
