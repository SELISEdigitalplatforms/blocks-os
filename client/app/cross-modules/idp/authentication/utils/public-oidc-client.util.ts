/**
 * Whether IAM treats the client as public: it has no client secret to show or rotate.
 * Not the same as the form's "Application type": a public client that receives its tokens in
 * cookies (what `blocks new web` creates) shows there as a Web application.
 */
export const isPublicOidcClient = (client: {
  clientType?: string | null;
  isDeviceFlowClient?: boolean;
}): boolean =>
  client.isDeviceFlowClient === true || (client.clientType ?? "").toLowerCase() === "public";
