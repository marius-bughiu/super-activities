## Placement

Place **Super Initialize** first in each entry point for **SUPER-001**.
Use **Clear Token Cache** after rotating credentials or signing out.
The activity can also run independently.

## Clear memory only

```xml
<http:ClearTokenCache xmlns:http="clr-namespace:Super.Http.Activities;assembly=Super.Http.Activities"
  DisplayName="Discard cached tokens" />
```

The activity clears all entries in this executor's shared cache. On Windows,
enable **Clear Windows disk cache** to remove the current user's encrypted
token file too. A successful call sets **Cleared** to True. If disk cleanup
fails, memory is still cleared and the activity raises a fixed error.

Other executors retain their own memory and can write new entries. Already
issued tokens, output variables and provider sessions remain valid. Use the
provider's revocation process when access must end.
