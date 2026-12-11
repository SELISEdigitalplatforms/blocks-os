/**
 * What the platform's error codes mean in plain words, for the Runs panel, the Logs panel and the ctx reference.
 * The codes are the SDK's `FnErrorCode`; a code without an entry shows the generic sentence.
 */
export interface IErrorHelp {
  /** One plain sentence about what happened. */
  plain: string;
  /** What the author can do. */
  fix: string;
}

export const GENERIC_ERROR_HELP: IErrorHelp = {
  plain: "The function stopped with an error.",
  fix: "Open the details to see what it logged, then fix the code and run it again.",
};

export const ERROR_HELP: Readonly<Record<string, IErrorHelp>> = {
  FN_NO_KEY: { plain: "The call had no project key.", fix: "Send the project key with the call." },
  FN_NO_TOKEN: { plain: "The caller was not signed in.", fix: "Send the sign-in token, or make the function public." },
  FN_BAD_TOKEN: { plain: "The sign-in token was not accepted.", fix: "Sign in again and retry." },
  FN_WRONG_TENANT: { plain: "The token belongs to another project.", fix: "Use a token of this project." },
  FN_ORIGIN_NOT_ALLOWED: { plain: "The browser page that made the call is not one of the project's domains.", fix: "Add the page's domain to the project's application domains and use https. Calls from a server are not affected." },
  FN_ACCESS_CHANGED: { plain: "The user's access changed after the sign-in token was issued.", fix: "Sign in again (or refresh the token) and retry." },
  FN_TENANT_PAUSED: { plain: "The functions of this project are paused.", fix: "Ask the project owner to resume them." },
  FN_WAKING: { plain: "The project was asleep and is starting.", fix: "Retry after a few seconds. The first call after sleep is slower." },
  FN_DB_QUOTA: { plain: "The project database is over its storage quota.", fix: "Delete data you do not need; reads and deletes still work. See Limits & plan." },
  FN_DB_LIMIT: { plain: "The project database has the most collections it may have (200).", fix: "Reuse a collection (add a type field) or drop unused ones." },
  FN_DB_RATE_LIMIT: { plain: "Too many database calls in a second.", fix: "Use insertMany and updateMany instead of a loop of single calls." },
  FN_DB_UNSAFE_INPUT: { plain: "The input holds a query operator or a prototype key.", fix: "Send plain values: no keys that start with $, no __proto__ or constructor." },
  FN_FORBIDDEN: { plain: "The caller is not allowed to do this.", fix: "Give the caller the right permission or role." },
  FN_NOT_FOUND: { plain: "There is no function with that name.", fix: "Check the name or the route." },
  FN_ROUTE_NOT_FOUND: { plain: "No route matches this method and path.", fix: "Check the routes in the function settings." },
  FN_INVALID_INPUT: { plain: "The input was not what the function expects.", fix: "Check the body and the query of the call." },
  FN_BODY_TOO_LARGE: { plain: "The request was bigger than the function accepts.", fix: "Send less data, or raise the size limit in the settings." },
  FN_RATE_LIMIT: { plain: "Too many calls came in a short time.", fix: "Wait a moment and retry, or raise the rate limit." },
  FN_TENANT_DISABLED: { plain: "Functions are switched off for this project.", fix: "Ask an admin to switch them on." },
  FN_FUNCTION_PAUSED: { plain: "This function is paused.", fix: "Resume it, then call it again." },
  FN_MIDDLEWARE_TIMEOUT: { plain: "A middleware took too long (over 5 s).", fix: "Make the middleware faster, or move slow work into the function." },
  FN_RESOURCE_TIMEOUT: { plain: "A platform resource answered too slowly.", fix: "Retry. Reduce what the call asks for." },
  FN_RESOURCE_BUSY: { plain: "A platform resource was busy.", fix: "Retry in a moment." },
  FN_RESOURCE_ERROR: { plain: "A platform resource failed.", fix: "Retry. If it keeps failing, look at the details." },
  FN_CACHE_INVALID: { plain: "The cache call was not valid.", fix: "Keys up to 256 characters, values up to 512 KB, a TTL of 1 second to 7 days." },
  FN_SECRET_NOT_FOUND: { plain: "The function asked for a secret that does not exist.", fix: "Add the secret, or fix the name in the code." },
  FN_SECRET_INVALID: { plain: "The secret name is not valid.", fix: "Use letters, digits and underscores." },
  FN_IPC_TOO_LARGE: { plain: "A message to the platform was too big (over 1 MB).", fix: "Send less data per call." },
  FN_IPC_UNKNOWN_OP: { plain: "The function asked the platform for something it does not offer.", fix: "Use only ctx members from the reference." },
  FN_IPC_BAD_MESSAGE: { plain: "A message to the platform was malformed.", fix: "Check the values you pass to ctx." },
  FN_DB_INVALID: { plain: "The database call was not valid.", fix: "Check the collection name and the filter or update." },
  FN_DB_FORBIDDEN: { plain: "The database call used something that is not allowed.", fix: "Avoid $where, $function, $out and $merge." },
  FN_DB_SYSTEM_COLLECTION: { plain: "The database call used a protected system collection (users, roles, permissions, secrets, data rules or Function* collections).", fix: "Use your own collection names." },
  FN_DB_UNAVAILABLE: { plain: "The database could not be reached.", fix: "Retry in a moment." },
  FN_DB_TOO_LARGE: { plain: "The database answer was too big (over 900 KB).", fix: "Add a limit or a projection." },
  FN_DB_TX_EXPIRED: { plain: "The transaction took longer than 10 seconds.", fix: "Do less inside the transaction." },
  FN_DB_DUPLICATE_KEY: { plain: "A document with the same unique value already exists.", fix: "Use another value, or update the existing document." },
  FN_CHANNELS_INVALID: { plain: "The channel name or message was not valid.", fix: "Channel names: letters, digits and _ . : - up to 128. Messages up to 64 KB." },
  FN_QUEUE_INVALID: { plain: "The background job or schedule was not valid.", fix: "Use a function of this app, a payload up to 256 KB and a time within 30 days." },
  FN_BAD_ITEM: { plain: "A background item could not be read.", fix: "Check what sends it (an Action or your code); it cannot run again. Delete it in Events." },
  FN_UNKNOWN_FUNCTION: { plain: "A background item named a function the live version does not have.", fix: "Deploy the function, or fix the name where the item is sent; then run it again in Events." },
  FN_STUCK: { plain: "A background item kept stopping the app before it finished.", fix: "Find what crashes (memory, an endless loop) in Logs, fix it, then run it again in Events." },
  FN_BLOCKS_INVALID: { plain: "The Blocks API call was not valid.", fix: "Check the values you pass to ctx.blocks." },
  FN_BLOCKS_UNAVAILABLE: { plain: "The project has no Blocks API to call.", fix: "Set up the project's Blocks API, then retry." },
  FN_SEND_INVALID: { plain: "The ctx.send call was not valid.", fix: "Send only actions declared in .blocks/actions.json, or functions of this app, with a JSON object up to 64 KB." },
  FN_SEND_LIMIT: { plain: "Too many sends.", fix: "At most 100 sends per run, 20 per second for the project, and 5 sends deep." },
  FN_ACCESS_UNAVAILABLE: { plain: "The access check is not available now.", fix: "Try again later. The function did not run." },
  FN_NOTIFY_INVALID: { plain: "The ctx.notify call was not valid, or Blocks refused the notification.", fix: "Send a name, a payload of JSON up to 256 KB, up to 500 user ids, and filters of strings. The message names the field." },
  FN_NOTIFY_UNKNOWN: { plain: "The project has no notification with this name.", fix: "Add it in Secrets & Configs, Notification, or fix the name in the code." },
  FN_NOTIFY_BUILT_IN: { plain: "Built-in notifications cannot be sent from functions.", fix: "Add your own notification in Secrets & Configs, Notification, and send that one." },
  FN_NOTIFY_LIMIT: { plain: "Too many notifications.", fix: "At most 50 per second per instance. Send fewer, or name several users in one notification." },
  FN_NOTIFY_UNAVAILABLE: { plain: "Blocks notifications could not be reached.", fix: "Try again later." },
  FN_FETCH_INVALID: { plain: "The fetch call was not valid.", fix: "Use an http or https address without a user name or password." },
  FN_FETCH_BLOCKED: { plain: "Functions may not call this address.", fix: "Call public addresses only; call Blocks APIs with ctx.blocks." },
  FN_FETCH_TOO_LARGE: { plain: "The fetch body or answer was larger than 100 MB.", fix: "Send and fetch smaller bodies." },
  FN_FETCH_FAILED: { plain: "The fetch call failed.", fix: "Check that the address can be reached and the whole call ends within 5 minutes." },
  FN_FETCH_LOOP: { plain: "Functions called each other too deep.", fix: "Do not let functions call each other in a loop (5 deep at most)." },
  FN_WEBSOCKETS_OFF: { plain: "WebSockets are turned off for this project.", fix: "Use normal HTTP calls, or ask the project owner to turn WebSockets on." },
  FN_TIMEOUT: { plain: "The call took too long.", fix: "Move long work to a background run with ctx.queue.add." },
  FN_ERROR: { plain: "The function threw an error.", fix: "Open the details to see what it logged." },
  FN_HANDLER_THREW: { plain: "The function threw an error.", fix: "Open the details to see what it logged." },
};

export const errorHelp = (code: string | null | undefined): IErrorHelp => (code ? ERROR_HELP[code] : undefined) ?? GENERIC_ERROR_HELP;
