## Read values

1. Set **Document** to JSON text, a JObject or another JToken, or a dictionary such as a queue
   item's `SpecificContent`.
2. Choose the **Language** and enter the **Query**.
3. Set the type argument `T` to the type of one value. The registered default is `String`.
4. Bind **Value** for the first match or **Values** for all matches. Check **Found** before
   using **Value**, or turn on **Throw on missing**.

| Task | JSONPath | JMESPath |
| --- | --- | --- |
| Status of an order | `$.status` | `status` |
| Open orders | `$.orders[?(@.open == true)].id` | `orders[?open].id` |
| Total amount | Not available | `sum(orders[*].amount)` |

JMESPath always returns one result. If it is an array, **Values** contains its items. Choose
`JArray` as type to get the array as one value. A null result means that nothing was found.

## Types

- `String` returns text without quotes. Numbers, Booleans, objects and arrays are returned as JSON text.
- `JToken`, `JObject` and `JArray` return a copy. Changing it does not change the document.
- Numbers must keep their value. `12.5` or null as `Int32` is an error, and so is `9007199254740993` as `Double`,
  which cannot hold all digits. Use a nullable type such as `Int32?` to accept null.
- Text becomes a number only if it is written like a number in JSON, such as `"-12.5"`. `"12,50"`, `"1,234.5"` and
  `"007"` are errors. Use `String` and convert such text yourself.
- Text becomes a `DateTime` or `DateTimeOffset` only in the form `2026-12-01`, `2026-12-01T08:00` or
  `2026-12-01T08:00:00`, with up to seven decimals and an optional `Z` or offset. `"03.04.2026"` is an error.
- A date that ends in `Z` becomes a UTC `DateTime`. One with another offset is converted to local time. Use
  `DateTimeOffset` to keep the offset. A date without an offset then gets the local one.

The same rules apply inside arrays, lists and dictionaries, for example with `Int32()` as type. A number with a fraction
has already been read as a double, which keeps 15 to 17 digits. A `Decimal` cannot bring lost digits back.

## Limits

Expressions can have 4,096 characters, 128 nested parts in JMESPath and 64 filters in JSONPath. They must come from
a trusted source. A regular expression in a JSONPath filter has 250 ms per value. JSONPath follows Json.NET. Filters need parentheses, a
negative index needs a slice such as `[-1:]` and script expressions are rejected. In JMESPath, write text and dates in
single quotes. A JObject from Deserialize JSON can contain converted dates. Queries read them as text such as
`2026-12-01T08:00:00Z`. The [JSON guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/json-activities.md) explains both languages and lists the differences from RFC 9535.

## Minimal XAML

The value is `A17`.

```xml
<super:QueryJson x:TypeArguments="x:String"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Json.Activities;assembly=Super.Json.Activities"
    Document="[CObj(&quot;{&quot;&quot;id&quot;&quot;:&quot;&quot;A17&quot;&quot;}&quot;)]" Query="$.id" ThrowOnMissing="True" />
```
