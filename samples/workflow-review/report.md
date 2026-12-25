### Workflow changes

`before` → `after`: 3 files, 9 changes.

#### `.objects`

- **Changed** Element `Post` in `Finance` > `1.0` > `Invoice`
  - `TargetAnchorable.FullSelectorArgument`: `<webctrl id='submit' tag='BUTTON' />` → `<webctrl id='post-invoice' tag='BUTTON' />`

#### `Main.xaml`

- **Renamed** argument `in_Amount` → `in_NetAmount` (In Decimal, line 11)
- **Added** argument `in_TaxRate` (In Decimal, line 12)
- **Changed** Assign `Calculate total` (line 29, `Assign_1`) in `Post an invoice`
  - `Value`: `[in_Amount * 1.19D]` → `[in_NetAmount * (1D + in_TaxRate)]`
- **Added** If `Ask for approval above the limit` (line 37, `If_1`) in `Post an invoice`
  - `Condition`: `[total > 10000D]`
- **Added** LogMessage `Log approval` (line 39, `LogMessage_2`) in `Post an invoice` > `Ask for approval above the limit (Then)`
  - `Level`: `Warn`
  - `Message`: `["Invoice " & in_InvoiceNumber & " needs an approval."]`
- **Moved** LogMessage `Log total` (line 48, `LogMessage_1`) to another place in `Post an invoice`

#### `project.json`

- **Changed** dependency `UiPath.System.Activities`
  - `Version`: `[25.10.0]` → `[26.8.2]`
- **Changed** setting `projectVersion`
  - `Value`: `1.0.0` → `1.0.1`

1 other file differs only in layout or formatting.
