# Validation on a test Robot

Follow the [project generation steps](../../../docs/robot-compatibility.md#reproduce-the-cli-checks)
on Windows with `--platform Windows` and on Linux or macOS with `--platform Portable`.
Use separate output folders. For a .NET 8 target, open `SuperValidateWindows8` and
`SuperValidatePortable8` in Studio with the local feed enabled. Each uses the same
[VB workflow](Main.xaml) and only one direct dependency, `M.Super.Activities`.
CI restores, analyzes and packs the projects. Run the following checks separately
on licensed test Robots with access to that package version.

## Studio designer

**Validate Arguments** and **Validate Data Table** edit their rules in Studio's
dictionary editor. Run these steps in each Studio version that you support.

1. In a new workflow, create the argument `in_Amount` (Double) and the variable `email`
   (String). Drag **Validate Arguments** from **Building Blocks** into the workflow and
   open **Rules**.
2. Add the rows `in_Amount` with `number 0.01..1000` and `email` with `required; email`.
   Expect the column titles **Argument or variable** and **Rules**. Record whether the
   value needs quotation marks and whether the editor accepts a regular expression such as
   `regex [A-Z]{2}\;[0-9]+`.
3. Save, reopen and compare the rows, their order and their text. Do the same for
   **Validate Data Table** with the column names `Order ID` and `Culture`.
4. Change `number` to `numbr` and expect a validation error that lists the rules. Change
   `email` to `mail` in the first column and expect a warning that nothing in scope has
   that name. Note where Studio shows both messages. If it stores the rules as an
   expression, the first error appears only when the workflow runs.
5. Create a global variable in the Data Manager and enter its name in the first column.
   Expect the same warning, because the variable is not part of the workflow.
6. Add a second row with the name `email`. Record what the editor does with the duplicate.
7. Rename `in_Amount` in the Arguments panel. The name in **Rules** is text, so expect the
   warning from step 4 until you change it as well.
8. Bind **Errors** to a `Super.Activities.DataValidationError[]` variable and the two row
   outputs to `DataTable` variables. Save, reopen and compare them.

## Normal run

1. Run the generated project. Expect these lines.

   ```text
   Validate Arguments found 1 problem.
   "amount" [number] The value must be at least 0.01.
   This project has no UiPath.Core.BusinessRuleException. REFramework treats this error as a system exception and can retry the item. Install a compatible UiPath.System.Activities package to raise a business exception.
   Validate Data Table found 5 problems.
   "DueDate" [missing] The column is missing.
   "Currency" [missing] The column is missing.
   Row 2 "Amount" [number] The value must be a number.
   Row 4 "OrderId" [required] The value is missing.
   Row 5 "Amount" [number] The value must be at least 0.01.
   This project has no UiPath.Core.BusinessRuleException. REFramework treats this error as a system exception and can retry the item. Install a compatible UiPath.System.Activities package to raise a business exception.
   Exception type Super.Activities.DataValidationException
   Validation checks passed
   ```

2. Add `UiPath.System.Activities` in a copy of the project and run it again. The two long
   lines disappear and the last but one reads
   `Exception type UiPath.Core.BusinessRuleException`.

The workflow itself compares the problems, the number of valid and error rows and the
unchanged input.

## REFramework with a queue

This run decides whether an invalid item is really treated as a business exception and
not retried. Use a test folder and synthetic data.

1. Create a project from Studio's **Robotic Enterprise Framework** template. Record the
   version of Studio, of the template and of `UiPath.System.Activities`. Add
   `M.Super.Activities`.
2. Create a queue with **Auto Retry** on and at least one retry. Add three items with the
   text field `Amount`. Use the values `10`, `ten` and `20`.
3. In `Process.xaml`, assign `in_TransactionItem.SpecificContent("Amount").ToString` to a
   String variable `amount`. Add **Validate Arguments** with the row `amount` and
   `required; number 0.01..`. After it, throw a `System.Exception` if `amount` is `20`.
4. Run the process and compare the queue.

| Item | Expected result |
| --- | --- |
| `10` | Successful |
| `ten` | Failed with a business exception. The reason is `Validate Arguments found 1 problem.` and the line that names `amount`. The value `ten` does not appear. Orchestrator creates no retry of the item. |
| `20` | Failed with an application exception and retried. This confirms that the retry works. |

5. Check that the job continues after `ten` without starting the applications again.
6. Run the [sample workflow](../../../samples/reframework-validation/README.md) and compare
   its output.

Record the project target, OS, Studio and Robot builds, package versions and outcomes for
[#101](https://github.com/marius-bughiu/super-activities/issues/101).
Keep raw logs and stack traces in the test environment.
