# Write an HTML report from a data table

[Main.xaml](Main.xaml) fills [orders.html](Templates/orders.html) with two synthetic orders from a data table.
[Render Template File](../../src/Super.Activities/Documentation/activities/RenderTemplateFile.md) adds one table row for each
data row and includes [footer.html](Templates/parts/footer.html). The text can be the body of an email.

1. [Set up the local build](../README.md) of `M.Super.Activities`.
2. Copy the supplied **Main.xaml** and **Templates** folder to the project root.
   Run **Main.xaml** as the entry point.
3. Compare the text in the Output panel.

   ```html
   <h1>Open orders</h1>
   <table>
     <tr><th>#</th><th>Customer</th><th>Due</th><th>Amount</th></tr>
     <tr class="late"><td>1</td><td>Miller &amp; Sons</td><td>2026-12-01</td><td>1,250.50 EUR</td></tr>
     <tr><td>2</td><td>&lt;script&gt;alert(1)&lt;/script&gt;</td><td>2027-01-15</td><td>99.00 EUR</td></tr>
   </table>
   <p>Sent by the Open orders process.</p>
   ```

The second customer has a name with HTML code. The browser shows it as text, because every value is encoded.
Set **Culture** to `de-DE` to write `1.250,50` instead of `1,250.50`.

The template opens and closes the table inside of the list, so an empty data table gives one sentence and no empty table.
Remove the step **Add the orders** to see it.
