using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.PricingModule.Core.MCP.ProductSetup;

// A price section written as one object, or as a list of them for several currencies; written back the same way, one
// entry as an object, so a product's price as get_product shows it and sent back is the same section.
public class PriceProductSectionConverter : JsonConverter<PriceProductSection>
{
    public override PriceProductSection Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var section = AbstractTypeFactory<PriceProductSection>.TryCreateInstance();

        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject:
                section.Prices = [JsonSerializer.Deserialize<PriceSectionEntry>(ref reader, options)];
                break;
            case JsonTokenType.StartArray:
                section.Prices = JsonSerializer.Deserialize<List<PriceSectionEntry>>(ref reader, options) ?? [];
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
}
