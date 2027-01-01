using System;
using System.Reflection;
using HotChocolate.Configuration;
using HotChocolate.Types.Descriptors.Definitions;
using HotChocolate.Types.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Geex.Validation
{
    /// <summary>
    /// Type interceptor for converting ValidateAttribute to ValidateDirective
    /// </summary>
    public class ValidateAttributeTypeInterceptor : TypeInterceptor
    {
        public override void OnBeforeCompleteType(ITypeCompletionContext completionContext, DefinitionBase definition)
        {
            if (definition is ObjectTypeDefinition objectTypeDefinition)
            {
                ProcessObjectTypeFields(objectTypeDefinition, completionContext);
            }
            else if (definition is InputObjectTypeDefinition inputObjectTypeDefinition)
            {
                ProcessInputObjectTypeFields(inputObjectTypeDefinition, completionContext);
            }

            base.OnBeforeCompleteType(completionContext, definition);
        }

        private void ProcessObjectTypeFields(ObjectTypeDefinition objectTypeDefinition, ITypeCompletionContext completionContext)
        {
            var logger = completionContext.Services.GetService<ILogger<ValidateAttributeTypeInterceptor>>();

            foreach (var fieldDefinition in objectTypeDefinition.Fields)
            {
                // Process field arguments
                foreach (var argumentDefinition in fieldDefinition.Arguments)
                {
                    ProcessArgumentAttributes(argumentDefinition, completionContext, logger);
                }
            }
        }

        private void ProcessInputObjectTypeFields(InputObjectTypeDefinition inputObjectTypeDefinition, ITypeCompletionContext completionContext)
        {
            var logger = completionContext.Services.GetService<ILogger<ValidateAttributeTypeInterceptor>>();

            foreach (var fieldDefinition in inputObjectTypeDefinition.Fields)
            {
                ProcessInputFieldAttributes(fieldDefinition, completionContext, logger);
            }
        }

        private static ValidateDirective Bind(ValidateAttribute attribute, Type input, string path)
        {
            try
            {
                return new ValidateDirective
                {
                    RuleKey = attribute.RuleKey,
                    Rule = ValidateRule.FromRuleKey(attribute.RuleKey, input),
                    Message = attribute.Message
                };
            }
            catch (ArgumentException error)
            {
                throw new InvalidOperationException($"Invalid validation on {path}. {error.Message}", error);
            }
        }

        private void ProcessArgumentAttributes(ArgumentDefinition argumentDefinition, ITypeCompletionContext completionContext, ILogger logger)
        {
            if (argumentDefinition.Parameter != null)
            {
                var validateAttributes = argumentDefinition.Parameter.GetCustomAttributes<ValidateAttribute>();
                foreach (var validateAttribute in validateAttributes)
                {
                    var parameter = argumentDefinition.Parameter;
                    var directive = Bind(validateAttribute, parameter.ParameterType, $"{parameter.Member.Name}.{parameter.Name}");
                    argumentDefinition.AddDirective(directive, completionContext.TypeInspector);
                    logger?.LogInformation($"Applied ValidateAttribute to argument: {argumentDefinition.Name}, RuleKey: {validateAttribute.RuleKey}");
                }
            }
        }

        private void ProcessInputFieldAttributes(InputFieldDefinition fieldDefinition, ITypeCompletionContext completionContext, ILogger logger)
        {
            if (fieldDefinition.Property != null)
            {
                var validateAttributes = fieldDefinition.Property.GetCustomAttributes<ValidateAttribute>();
                foreach (var validateAttribute in validateAttributes)
                {
                    var property = fieldDefinition.Property;
                    var directive = Bind(validateAttribute, property.PropertyType, $"{property.DeclaringType?.Name}.{property.Name}");
                    fieldDefinition.AddDirective(directive, completionContext.TypeInspector);
                    logger?.LogInformation($"Applied ValidateAttribute to input field: {fieldDefinition.Name}, RuleKey: {validateAttribute.RuleKey}");
                }
            }
        }
    }
}
