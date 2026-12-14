#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace FluentValidation;

using System.Text.Json;

using ConradSix.C4M.Services;
using ConradSix.C4M.Services.Model;
using ConradSix.C4M.Validation;

public static class CmsEngineValidationExtensions
{
    public static IRuleBuilderOptions<T, string> Slug<T>(this IRuleBuilder<T, string> ruleBuilder) =>
        ruleBuilder.SetValidator(new SlugPropertyValidator<T>());

    internal static IRuleBuilderOptions<T, TItem> NewBlock<T, TItem>(
        this IRuleBuilderInitialCollection<T, TItem> ruleBuilder)
        where TItem : INewBlock
        =>
        ruleBuilder.SetValidator(new NewBlockValidator<TItem>());

    internal static IRuleBuilderOptions<T, TProperty> NewBlock<T, TProperty>(
        this IRuleBuilder<T, TProperty> ruleBuilder)
        where TProperty : INewBlock
        =>
        ruleBuilder.SetValidator(new NewBlockValidator<TProperty>());

    internal static IRuleBuilderOptions<T, TProperty> ExistingBlock<T, TProperty>(
        this IRuleBuilder<T, TProperty> ruleBuilder)
        where TProperty : IExistingBlock
        =>
        ruleBuilder.SetValidator(new ExistingBlockValidator<TProperty>());

    internal static IRuleBuilderOptions<T, TItem> ExistingBlock<T, TItem>(
        this IRuleBuilderInitialCollection<T, TItem> ruleBuilder)
        where TItem : IExistingBlock
        =>
        ruleBuilder.SetValidator(new ExistingBlockValidator<TItem>());

    // Page metadata is a JSON object, which its type ensures, of at most 8 KB.
    internal static IRuleBuilderOptions<T, TMetadata> PageMetadata<T, TMetadata>(
        this IRuleBuilder<T, TMetadata> ruleBuilder)
        where TMetadata : IReadOnlyDictionary<string, JsonElement>?
        =>
        ruleBuilder
            .Must(metadata => PageMetadataJson.Serialize(metadata) is not null)
            .WithMessage(PageMetadataJson.TooLarge);

    // A block given an instance id needs a non-empty one that no other block in the request has. The engine checks the
    // ids it chooses and the reused blocks' ids when it saves.
    internal static IRuleBuilderOptionsConditions<T, IReadOnlyList<TBlock>> UniqueInstanceIds<T, TBlock>(
        this IRuleBuilder<T, IReadOnlyList<TBlock>> ruleBuilder,
        Func<TBlock, Guid?> instanceId)
        =>
        ruleBuilder.Custom((blocks, context) =>
        {
            var seen = new HashSet<Guid>();
            for (var index = 0; index < blocks.Count; index++)
            {
                if (instanceId(blocks[index]) is not { } id)
                {
                    continue;
                }

                if (id == Guid.Empty)
                {
                    context.AddFailure($"{context.PropertyPath}[{index}].InstanceId", "A block's instanceId must not be empty.");
                }
                else if (!seen.Add(id))
                {
                    context.AddFailure($"{context.PropertyPath}[{index}].InstanceId", "Each block's instanceId must be unique within the page.");
                }
            }
        });
}
