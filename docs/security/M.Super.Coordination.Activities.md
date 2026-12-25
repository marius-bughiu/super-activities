# M.Super.Coordination.Activities

Locks, semaphores, rate limits and circuits [between robots](../coordination.md), and [Run Once](../run-once.md). The package
works without any other Super package. It keeps its state on a server of yours.

## Destinations

The package connects only to the server in the **Connection string** of a step. There is no built-in address.

| Destination | When | What is sent |
| --- | --- | --- |
| Your SQL Server or PostgreSQL | The step has this provider. The project supplies the driver, `Microsoft.Data.SqlClient` or `Npgsql`. | The sign-in, and the [state](#data) |
| Your Redis or Valkey server | The step has this provider | The sign-in, and the state |
| Your Azure Blob container over HTTPS, or plain HTTP on the same computer | The step has this provider. It supports only locks and semaphores. | The SAS address and lease requests |

The [network settings](../outbound-http.md) of Super do not apply. Blob requests use the proxy and the certificates of the
machine and follow no redirect. The other three use the settings of their driver:

- Redis encrypts only with `ssl=true` in the connection string.
- `Npgsql` uses TLS only if the server offers it. Set `SSL Mode=VerifyFull` to require it and to check the server.
- SQL Server follows `Encrypt` and `TrustServerCertificate` of the connection string.

## Data

On the server the package stores:

- a SHA-256 hash of the scope and the name of the resource or step, after a prefix such as `super:lock:` or `super:step:`
- a random ID of the holder, times, counters and the mark that a step is done
- the outputs of **Run Once**, only if the author binds them. They have up to 16 KB and are readable text.

A hash hides a name from a quick look. Someone who can guess the name can check the guess. The Robot log gets the activity, the
kind, the provider, the outcome, the wait and the first 12 characters of the hash. An `ActivitySource` and a `Meter` named
`Super.Coordination.Activities` offer similar facts to tools in the job process. None contains the name, the connection string or an output.

## Local files

None. Run the two scripts in the package yourself to create the table for SQL Server or PostgreSQL.

On Windows the SQL Server driver loads the native library `Microsoft.Data.SqlClient.SNI.dll`. If .NET does not find it, the
package looks for `Microsoft.Data.SqlClient.SNI.runtime` in the NuGet folder of the driver, then in `NUGET_PACKAGES` and in the
profile of the user. [Protect these folders](host-hardening.md#super-h004).

## Secrets

The connection string or SAS address is a `SecureString` input. Keep it in a credential asset. If the server refuses, the error
has only its code. It leaves out the server, the login and the text of the driver.

## Permissions

- SQL Server and PostgreSQL: the role `super_coordination` from the script. It can select, insert, update and delete in one table.
  On SQL Server a plain lock needs only the login. No activity creates a table.
- Redis: the keys that start with `super:`, and the [listed commands](../coordination-stores.md).
- Azure Blob: a SAS with the permission Write on one container.

On Redis, expired records disappear by themselves. For SQL Server and PostgreSQL schedule the cleanup in the
[guide](../run-once.md). **Run Once** remembers a step for 30 days by default.

## Cryptography

SHA-256 for the names. TLS for blob requests. The drivers of the other servers bring their own TLS.
See the [inventory](cryptography.md#inventory).

## When it fails

It fails closed, because work without the lock could run twice.

- Without a lock, a slot or an answer from the server the step raises an error and its body does not run.
- If a lease is lost, the scope cancels the body and raises `LeaseLostException`. A step in the body that cannot be canceled
  can still finish. The package has no fencing token.
- **Run Once** runs a step at least once. A crash after the side effect and before the mark repeats it.
- `SUPER_DISABLED` does [not turn it off](../configuration.md#start-with-the-two-operations-switches).

Anyone who can write to the table, the keys or the container can release locks, block jobs or mark steps as done.
