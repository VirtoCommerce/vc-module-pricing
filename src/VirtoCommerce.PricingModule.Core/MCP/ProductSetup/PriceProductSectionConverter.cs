using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.PricingModule.Core.MCP.ProductSetup;

// A price section written as one object, or as a list of them for several currencies; written back the same way, one
// entry as an object, so a product's price as get_product shows it and sent back is the same section. Each entry is read
// as the type AbstractTypeFactory<PriceSectionEntry> creates, so a solution's own entry type gets its fields.
public class PriceProductSectionConverter : JsonConverter<PriceProductSection>
{
    public override PriceProductSection Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var section = AbstractTypeFactory<PriceProductSection>.TryCreateInstance();
        var entryType = AbstractTypeFactory<PriceSectionEntry>.TryCreateInstance().GetType();

        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject:
                section.Prices = [(PriceSectionEntry)JsonSerializer.Deserialize(ref reader, entryType, options)];
                break;
            case JsonTokenType.StartArray:
                section.Prices = ReadList(ref reader, entryType, options);
                break;
            default:
                throw new JsonException("A price is an object, or a list of objects, one per currency.");
        }

        return section;
    }

    public override void Write(Utf8JsonWriter writer, PriceProductSection value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);

        if (value.Prices?.Count == 1)
        {
            JsonSerializer.Serialize(writer, value.Prices[0], options);
        }
        else
        {
            JsonSerializer.Serialize(writer, value.Prices ?? [], options);
        }
    }

    // The list is read whole, not entry by entry, so a refusal names the entry's place in it.
    private static List<PriceSectionEntry> ReadList(ref Utf8JsonReader reader, Type entryType, JsonSerializerOptions options)
    {
        var entries = (IEnumerable)JsonSerializer.Deserialize(ref reader, typeof(List<>).MakeGenericType(entryType), options);

        return entries.Cast<PriceSectionEntry>().ToList();
    }
}
