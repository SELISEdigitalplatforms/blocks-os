import {
  GuideCode,
  GuideContent,
} from "@/modules/logic/workflow/components/node-guides/node-guide-content";
import { useT } from "@seliseblocks/genesis-os";

/** One short example per body type (H13), in the order the Body Content Type select offers them. */
const HTTP_BODY_EXAMPLES: ReadonlyArray<{ captionKey: string; code: string }> = [
  { captionKey: "EXAMPLE_JSON", code: `{ "name": "{{$json.name}}", "count": {{$json.count}} }` },
  { captionKey: "EXAMPLE_TEXT", code: `{{$json.message}}` },
  {
    captionKey: "EXAMPLE_XML",
    code: `<order id="{{$json.id}}"><total>{{$json.total}}</total></order>`,
  },
  { captionKey: "EXAMPLE_HTML", code: `<p>{{$json.message}}</p>` },
  { captionKey: "EXAMPLE_FORM", code: `q    = {{$json.query}}\npage = 1` },
  {
    captionKey: "EXAMPLE_MULTIPART",
    code: `title = {{$json.body.title}}\ndoc   = {{$json.files[0].fileId}}`,
  },
  { captionKey: "EXAMPLE_BINARY_FILE", code: `{{$json.files[0].fileId}}` },
  { captionKey: "EXAMPLE_BINARY_BASE64", code: `data:text/plain;base64,aGVsbG8=` },
];

export const NodeGuideActionHttpRequestV1 = () => {
  const { t } = useT("logic.workflow.nodes.guides");
  return (
    <GuideContent
      title={t("NODE_GUIDE_ACTION_HTTP_REQUEST_V1.HTTP_REQUEST_ACTION")}
      description={t("NODE_GUIDE_ACTION_HTTP_REQUEST_V1.USE_THIS_NODE_TO")}
      steps={[
        t("NODE_GUIDE_ACTION_HTTP_REQUEST_V1.CHOOSE_THE_REQUEST_METHOD"),
        t("NODE_GUIDE_ACTION_HTTP_REQUEST_V1.TURN_ON_SEND_QUERY"),
        t("NODE_GUIDE_ACTION_HTTP_REQUEST_V1.TURN_ON_SEND_HEADERS"),
        t("NODE_GUIDE_ACTION_HTTP_REQUEST_V1.OPTIONALLY_PICK_AUTHENTICATION_BLOCKS"),
        t("NODE_GUIDE_ACTION_HTTP_REQUEST_V1.TURN_ON_SEND_BODY"),
        t("NODE_GUIDE_ACTION_HTTP_REQUEST_V1.TEST_THE_REQUEST_AND"),
      ]}
      sections={[
        {
          title: t("NODE_GUIDE_ACTION_HTTP_REQUEST_V1.BODY_EXAMPLES"),
          content: (
            <div className="space-y-3">
              {HTTP_BODY_EXAMPLES.map((example) => (
                <div key={example.captionKey} className="space-y-1">
                  <p>{t(`NODE_GUIDE_ACTION_HTTP_REQUEST_V1.${example.captionKey}`)}</p>
                  <GuideCode>{example.code}</GuideCode>
                </div>
              ))}
            </div>
          ),
        },
      ]}
      notes={[
        t("NODE_GUIDE_ACTION_HTTP_REQUEST_V1.THE_NODE_SENDS_ONE"),
        t("NODE_GUIDE_ACTION_HTTP_REQUEST_V1.THE_RESPONSE_BODY_MUST"),
        t("NODE_GUIDE_ACTION_HTTP_REQUEST_V1.BODY_EDITING_IS_ONLY"),
        t("NODE_GUIDE_ACTION_HTTP_REQUEST_V1.IN_THE_JSON_BODY"),
        t("NODE_GUIDE_ACTION_HTTP_REQUEST_V1.A_CONTENT_TYPE_HEADER"),
        t("NODE_GUIDE_ACTION_HTTP_REQUEST_V1.FILES_ARE_READ"),
        t("NODE_GUIDE_ACTION_HTTP_REQUEST_V1.HEADERS_AND_QUERY_PARAMETERS"),
      ]}
    />
  );
};
