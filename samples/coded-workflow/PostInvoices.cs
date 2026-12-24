#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using Super.Extensions;
using UiPath.CodedWorkflows;

namespace InvoiceProcess;

public class PostInvoices : CodedWorkflow
{
    [Workflow]
    public decimal Execute(string[] amounts)
    {
        decimal total = 0;
        int rejected = 0;
        using (SuperCode.Scope("Post invoices"))
            foreach (var amount in amounts)
            {
                if (Post(amount) is { } posted) total += posted;
                else rejected++;
            }

        SuperCode.Track("InvoicesPosted", new Dictionary<string, object?>
        {
            ["Total"] = total,
            ["Rejected"] = rejected,
        });

        SuperCode.Step("Check the result", () =>
        {
            if (rejected == amounts.Length) throw new InvalidOperationException("No invoice was posted.");
        });
        return total;
    }

    // The outer step handles the exception of the inner one, so Super reports that fault as handled.
    private static decimal? Post(string amount) => SuperCode.Step("Post invoice", () =>
    {
        try
        {
            return SuperCode.Step("Read the amount", () => decimal.Parse(amount, CultureInfo.InvariantCulture));
        }
        catch (FormatException)
        {
            return (decimal?)null;
        }
    });
}
