# M.Super.Json.Activities

## Initial release

- Validate JSON text, a JSON token or a dictionary against a local schema before adding
  an item to a queue. Return every validation error with a JSON Pointer or raise one
  UiPath business exception.
- **Query JSON** reads typed values with JSONPath or JMESPath.
- **Set JSON Value** and **Remove JSON Value** change one value by JSON Pointer. **Merge JSON** applies an
  RFC 7396 merge patch and **Patch JSON** an RFC 6902 patch. The input document never changes.
- **Compare JSON** lists added, removed and changed values. It can leave out paths and tolerate
  another array order. .NET code can call `JsonComparer.Compare`.
- `JsonComparer.ToToken` reads a document with the same rules as the comparison and keeps up to 28 digits of a number.
- **Read JSON Lines** processes a file in batches with bounded memory. **Write JSON Lines** replaces
  or extends a file and keeps the previous content if a record fails.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Json.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.
