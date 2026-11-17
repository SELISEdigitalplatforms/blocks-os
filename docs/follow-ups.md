# Follow-ups

Open items found in review that are not blocking the merge.

## Logic area

- **Pin the SNS TopicArn(s) in configuration.** The SES receiver (`POST /logic/SesEvents/Receive`) checks the SNS signature, but not
  which topic signed it. Any AWS account can subscribe the endpoint and publish genuinely signed notifications, which become
  `MailBoxEntitys` rows for the tenant named by the mail's `X-Tenant-Id` header. No worse than before (before, no signature was
  needed). Accept only the configured topic ARN(s).
- **Bind logic's options from the view before adding any per-area key.** `WebhookUploadOptions`, `ScheduleExecutionHistoryOptions`,
  `MailAttachmentOptions` and `MailStatusEventOptions` are bound with `BindConfiguration`, which reads the root configuration, not
  `Areas:Logic` (only `ExecutionLogOptions` is bound again from logic's view). Nothing differs today, because no such key is under
  `Areas:Logic`; a future per-area key there would be missed. Bind them from the view (as `ExecutionLogOptions` is) first.
