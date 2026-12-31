using System;
using System.Collections;
using System.Threading.Tasks;

using HotChocolate;
using HotChocolate.Resolvers;
using HotChocolate.Types;

using Microsoft.Extensions.Logging;

namespace Geex.Validation
{
    /// <summary>
    /// Middleware for handling validation directives on arguments and input fields
    /// </summary>
    public class ValidateMiddleware
    {
        private readonly FieldDelegate _next;
        private readonly ILogger<ValidateMiddleware> _logger;

        public ValidateMiddleware(FieldDelegate next, ILogger<ValidateMiddleware> logger = null)
        {
            _next = next ?? throw new ArgumentNullException(nameof(next));
            _logger = logger;
        }

        public async Task InvokeAsync(IMiddlewareContext context)
        {
            try
            {
                var arguments = context.Selection.Field.Arguments;
                // Report all argument errors before descending into any input object.
                foreach (var argument in arguments)
                {
                    foreach (var directive in argument.Directives[ValidateDirective.DirectiveName])
                    {
                        var validation = directive.AsValue<ValidateDirective>();
                        ValidateValue(context, context.ArgumentValue<object>(argument.Name), validation, $"argument '{argument.Name}'");
                    }
                }

                foreach (var argument in arguments)
                {
                    var value = context.ArgumentValue<object>(argument.Name);
                    if (value != null) ValidateInput(context, value, argument.Type, $"argument '{argument.Name}'");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error occurred during validation middleware execution");
                var error = ErrorBuilder.New()
                    .SetMessage($"Validation middleware error: {ex.Message}")
                    .SetPath(context.Path)
                    .SetCode("VALIDATION_MIDDLEWARE_ERROR")
                    .Build();
                context.ReportError(error);
            }

            if (context.HasErrors)
            {
                context.Result = null;
                return;
            }

            await _next(context);
        }

        private void ValidateInput(IMiddlewareContext context, object input, IInputType type, string path)
        {
            if (type is NonNullType { Type: IInputType inner }) type = inner;
            if (type is ListType { ElementType: IInputType element } && input is IEnumerable items)
            {
                var index = 0;
                foreach (var item in items)
                {
                    if (item != null) ValidateInput(context, item, element, $"{path}[{index}]");
                    index++;
                }
                return;
            }

            if (type is not InputObjectType inputType) return;
            ValidateDirectives(context, input, inputType.Directives, path);
            foreach (var field in inputType.Fields)
            {
                var value = field.Property?.GetValue(input);
                if (value is IOptional optional)
                {
                    if (!optional.HasValue) continue;
                    value = optional.Value;
                }
                var fieldPath = $"{path}.{field.Name}";
                ValidateDirectives(context, value, field.Directives, fieldPath);
                if (value != null && field.Type.NamedType() is InputObjectType)
                    ValidateInput(context, value, field.Type, fieldPath);
            }
        }

        private void ValidateDirectives(IMiddlewareContext context, object? value, IDirectiveCollection directives, string path)
        {
            foreach (var directive in directives[ValidateDirective.DirectiveName])
            {
                if (directive.AsValue<ValidateDirective>() is { } validation)
                    ValidateValue(context, value, validation, path);
            }
        }

        private void ValidateValue(IMiddlewareContext context, object? value, ValidateDirective validationDirective, string fieldPath)
        {
            try
            {
                var rule = validationDirective.Rule;
                if (rule == null)
                {
                    _logger?.LogWarning("Validation rule '{RuleKey}' not found at {FieldPath}", validationDirective.RuleKey, fieldPath);
                    var error = ErrorBuilder.New()
                        .SetMessage($"Validation rule '{validationDirective.RuleKey}' not found at {fieldPath}")
                        .SetPath(context.Path)
                        .SetCode("VALIDATION_RULE_NOT_FOUND")
                        .Build();
                    context.ReportError(error);
                    return;
                }

                var validationResult = rule.Validate(value!);
                if (validationResult != ValidationResult.Success)
                {
                    var message = validationDirective.Message ?? validationResult.ErrorMessage ?? $"Validation failed for rule: {validationDirective.RuleKey}";
                    _logger?.LogDebug("Validation failed for rule '{RuleKey}' at {FieldPath}: {Message}", validationDirective.RuleKey, fieldPath, message);

                    var error = ErrorBuilder.New()
                        .SetMessage($"{message} at {fieldPath}")
                        .SetPath(context.Path)
                        .SetCode(ValidateRule.ValidationErrorCode)
                        .SetExtension("ruleKey", validationDirective.RuleKey)
                        .SetExtension("fieldPath", fieldPath)
                        .Build();
                    context.ReportError(error);
                    return;
                }

                _logger?.LogTrace("Validation passed for rule '{RuleKey}' at {FieldPath}", validationDirective.RuleKey, fieldPath);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Validation error for rule {RuleKey} at {FieldPath}", validationDirective.RuleKey, fieldPath);
                var error = ErrorBuilder.New()
                    .SetMessage($"Validation error for rule {validationDirective.RuleKey} at {fieldPath}: {ex.Message}")
                    .SetPath(context.Path)
                    .SetCode("VALIDATION_EXECUTION_ERROR")
                    .Build();
                context.ReportError(error);
            }
        }
    }
}
