using Uploader.Application.Abstractions;

namespace Uploader.Application.Mapping;

/// <summary>
/// The two rules that fix a value's spelling rather than look its meaning up: the ICD-10 dot and the
/// gene star. The term is already in the value - <c>C504</c> is <c>C50.4</c> without its dot,
/// <c>BRCA1*</c> is <c>BRCA1</c> with a placement mark - so they stay code, and hundreds of diagnosis
/// codes and gene symbols need no entries. A value whose meaning has to be known rather than read off
/// it, such as which instrument model a serial number is, is an entry in the mapping file instead. The
/// resolver asks the rules only after the mapping file, so an entry can override a rule for one value.
/// <para>
/// A rule answers a term when it computes one, "no term" for a stray gene star, and not found for
/// anything else - a field no rule covers, or a value the rule would hand back unchanged, which the
/// resolver has already tried as a term. The resolver checks a computed term against the live list,
/// so a term the catalogue lacks is reported as unmapped rather than failing the row.
/// </para>
/// </summary>
public static class CodeRules
{
    /// <summary>What the code rules compute for <paramref name="value"/> in <paramref name="field"/>.</summary>
    public static MappingAnswer Lookup(OntologyField field, string value)
    {
        if (field == OntologyFields.Diagnosis)
        {
            return Diagnosis(value);
        }

        return field == OntologyFields.FullySequencedGenes || field == OntologyFields.PartiallySequencedGenes
            ? Gene(value)
            : MappingAnswer.NotFound;
    }

    /// <summary>
    /// <c>Clinical.Diagnosis</c>, by the ICD-10 dot rule: the biobank exports codes without the dot
    /// (<c>C504</c>) and the Diagnosis ontology spells the subcategory out (<c>C50.4</c>). Only a
    /// four-character code has a subcategory to separate. A code the rule would hand back unchanged is
    /// not found - the resolver has already tried it as a term, and the rule has nothing to add.
    /// </summary>
    private static MappingAnswer Diagnosis(string code)
    {
        var trimmed = code.Trim();
        var term = trimmed.Length == 4 ? $"{trimmed[..3]}.{trimmed[3]}" : trimmed;
        return term.Length == 0 || term == code ? MappingAnswer.NotFound : MappingAnswer.Mapped(term);
    }

    /// <summary>
    /// <c>SamplePreparation.FullySequencedGenes</c> and <c>PartiallySequencedGenes</c>, by the gene
    /// star: the libraries table marks a gene whose coding regions are all covered with a star
    /// ("Genes (*all coding regions covered)"), and the sequencing API keeps it in the symbol. Which
    /// list a gene goes to is placement, and the mapper decides it from the star; the star itself is
    /// not part of the HGNC symbol (<c>BRCA1*</c> is not a term), so it comes off here. A stray star
    /// with no symbol is not a gene, on purpose. A symbol the rule would hand back unchanged is not
    /// found - the resolver has already tried it as a term, and the rule has nothing to add.
    /// </summary>
    private static MappingAnswer Gene(string gene)
    {
        var symbol = gene.Trim().TrimEnd('*');
        if (symbol.Length == 0)
        {
            return MappingAnswer.NoTerm;
        }

        return symbol == gene ? MappingAnswer.NotFound : MappingAnswer.Mapped(symbol);
    }
}
