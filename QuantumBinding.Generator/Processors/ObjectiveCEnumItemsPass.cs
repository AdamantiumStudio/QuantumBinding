using System.Linq;
using QuantumBinding.Generator.AST;
using QuantumBinding.Generator.CodeGeneration;

namespace QuantumBinding.Generator.Processors;

/// <summary>Takes the enum's name off its items, as Apple's headers write them: MTLLoadActionClear of MTLLoadAction is
/// Clear. EnumItemsRenamePass does it for names of the VK_IMAGE_TYPE_1D kind.</summary>
public class ObjectiveCEnumItemsPass : PreGeneratorPass
{
    public ObjectiveCEnumItemsPass()
    {
        Options.VisitEnums = true;
    }

    public override bool VisitEnum(Enumeration enumeration)
    {
        if (IsVisited(enumeration))
        {
            return false;
        }

        foreach (var item in enumeration.Items)
        {
            var name = ShortenName(item.Name, enumeration.OriginalName);
            var sameName = enumeration.Items.FirstOrDefault(x => x != item && x.Name == name);
            if (sameName == null)
            {
                item.Name = name;
            }
            else
            {
                // An older name of the same item adds nothing; another item keeps its long name.
                item.IsIgnored = sameName.Value == item.Value;
            }
        }

        return true;
    }

    private static string ShortenName(string item, string enumeration)
    {
        var length = 0;
        while (length < item.Length && length < enumeration.Length && item[length] == enumeration[length])
        {
            length++;
        }

        while (length > 0 && !(IsWordStart(item, length) && EndsWord(enumeration, length)))
        {
            length--;
        }

        var name = item[length..].TrimStart('_');
        if (char.IsDigit(name[0]))
        {
            return $"_{name}";
        }

        return CodeGenerator.ReservedWords.Contains(name) ? $"@{name}" : name;
    }

    private static bool IsWordStart(string name, int index)
    {
        return index < name.Length && !char.IsLower(name[index]);
    }

    /// <summary>Whether a word of the enum's name ends there; a set of flags has its last word in the plural.</summary>
    private static bool EndsWord(string enumeration, int index)
    {
        return index == enumeration.Length || char.IsUpper(enumeration[index]) || enumeration[index..] == "s";
    }
}
