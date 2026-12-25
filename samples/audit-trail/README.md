# Signed audit trail

These files set up the [audit trail](../../docs/audit-trail.md) of `M.Super.Audit.Activities`. Every name, ID
and address is synthetic. Replace them before use.

| File | Use |
| --- | --- |
| [settings-azure.json](settings-azure.json) | Machine settings for a Windows Robot with Azure Key Vault and an append blob container |
| [settings-aws.json](settings-aws.json) | Machine settings for a Robot on an EC2 instance with AWS KMS and S3 |
| [key-vault-role.json](key-vault-role.json) | Azure role that can sign and nothing else |
| [storage-role.json](storage-role.json) | Azure role that can add blobs and blocks and nothing else |
| [kms-key-policy.json](kms-key-policy.json) | KMS key policy with separate robots, auditors and key administrators |
| [s3-writer-policy.json](s3-writer-policy.json) | IAM policy for the role of the robots |

A test loads both settings files and checks that no robot permission goes beyond signing and adding.
The roles and policies were not tried in a live account. See the
[open checks](../../docs/robot-compatibility.md#verify-the-audit-trail).

1. Add the settings to the [machine file](../../docs/machine-configuration.md) of a test Robot.
2. Run a process that depends on `M.Super.Audit.Activities` and starts with **Super Initialize**. Under
   **Additional events** select **Run lifecycle** and **Activity faults**.
3. Download the container or the bucket to a folder named `trail` and the public key to `key.pem`. The guide has
   [the commands](../../docs/audit-trail.md#verify-a-trail).
4. Check it.

   ```sh
   super audit verify trail --key key.pem
   ```

Then change one character in a downloaded file and run the command again. It names the first record that no
longer fits.
