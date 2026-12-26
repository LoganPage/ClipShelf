"""Builds the unsigned ClipShelf iPhone shortcut. iOS only imports signed files, so sign it on a Mac:

  shortcuts sign --mode anyone --input ClipShelf-unsigned.shortcut --output ClipShelf.shortcut

Then replace ClipShelf/Assets/ClipShelf.shortcut, which ships with the app, so users never need a Mac.
Never re-export it from the Shortcuts app: that copy contains your address. This file holds no address or token: iOS asks for the connection address on import.
"""
import pathlib, plistlib, sys, uuid

def uid(): return str(uuid.uuid4()).upper()
address, clip, count, text, kind, shot, taken, stamp, reply, want_shot, want_clip, shot_jpeg, clip_jpeg, clip_reply, share_jpeg, value, one, one_file, many, many_file, notice = (uid() for _ in range(21))
def output(source, name): return {"Type": "ActionOutput", "OutputUUID": source, "OutputName": name}
def attach(source, name): return {"Value": output(source, name), "WFSerializationType": "WFTextTokenAttachment"}
def token(source, name): return {"Value": {"string": "\ufffc", "attachmentsByRange": {"{0, 1}": output(source, name)}}, "WFSerializationType": "WFTextTokenString"}
def plain(string): return {"Value": {"string": string}, "WFSerializationType": "WFTextTokenString"}
def field(key, source, name): return {"WFItemType": 0, "WFKey": plain(key), "WFValue": token(source, name)}
def action(name, **parameters): return {"WFWorkflowActionIdentifier": "is.workflow.actions." + name, "WFWorkflowActionParameters": parameters}

def variable(name): return {"Type": "Variable", "VariableName": name}
def attached(value): return {"Value": value, "WFSerializationType": "WFTextTokenAttachment"}
def string(value): return {"Value": {"string": "\ufffc", "attachmentsByRange": {"{0, 1}": value}}, "WFSerializationType": "WFTextTokenString"}
def post_image(jpeg, source, **extra):
    url = {"Value": {"string": "\ufffc/image?from=" + source, "attachmentsByRange": {"{0, 1}": output(address, "Text")}}, "WFSerializationType": "WFTextTokenString"}
    return action("downloadurl", WFURL=url, WFHTTPMethod="POST", WFHTTPBodyType="File", ShowHeaders=False,
                  WFRequestVariable=attach(jpeg, "Converted Image"), **{"UUID": uid(), **extra})
# JPEG also makes HDR screenshots readable: Windows has no decoder for their 10-bit HEIC.
def jpeg(result, source): return action("image.convert", UUID=result, WFInput=source, WFImageFormat="JPEG", WFImageCompressionQuality=0.92, WFImagePreserveMetadata=False)
def when(source, inside, otherwise=None):
    group = uid()
    return [action("conditional", GroupingIdentifier=group, WFControlFlowMode=0, WFCondition=100, WFInput={"Type": "Variable", "Variable": source}), *inside,
            *([action("conditional", GroupingIdentifier=group, WFControlFlowMode=1), *otherwise] if otherwise else []),
            action("conditional", GroupingIdentifier=group, WFControlFlowMode=2, UUID=uid())]
def each(source, inside):
    group = uid()
    return [action("repeat.each", GroupingIdentifier=group, WFControlFlowMode=0, WFInput=source), *inside, action("repeat.each", GroupingIdentifier=group, WFControlFlowMode=2, UUID=uid())]

# The PC decides what it wants; the shortcut only reports and follows, so rules can change without signing again.
exchange = [
    action("getclipboard", UUID=clip),
    action("count", UUID=count, WFCountType="Items", Input=attach(clip, "Clipboard")),
    action("detect.text", UUID=text, WFInput=attach(clip, "Clipboard")),
    action("getitemtype", UUID=kind, WFInput=attach(clip, "Clipboard")),
    action("getlastscreenshot", UUID=shot, WFGetLatestPhotoCount=1),
    *when(attach(shot, "Latest Screenshots"), [
        action("properties.images", UUID=taken, WFInput=attach(shot, "Latest Screenshots"), WFContentItemPropertyName="Date Taken"),
        action("format.date", UUID=stamp, WFDate=token(taken, "Date Taken"), WFDateFormatStyle="ISO 8601", WFISO8601IncludeTime=True),
        action("setvariable", WFVariableName="Shot", WFInput=attach(stamp, "Formatted Date")),
    ]),
    action("downloadurl", UUID=reply, WFURL=token(address, "Text"), WFHTTPMethod="POST", WFHTTPBodyType="JSON", ShowHeaders=False,
           WFJSONValues={"Value": {"WFDictionaryFieldValueItems": [field("text", text, "Text"), field("count", count, "Count"), field("type", kind, "Type"),
                                                                   {"WFItemType": 0, "WFKey": plain("shot"), "WFValue": string(variable("Shot"))},
                                                                   {"WFItemType": 0, "WFKey": plain("v"), "WFValue": plain("3")}]},
                         "WFSerializationType": "WFDictionaryFieldValue"}),
    action("setvariable", WFVariableName="Reply", WFInput=attach(reply, "Contents of URL")),
    action("getvalueforkey", UUID=want_shot, WFInput=attach(reply, "Contents of URL"), WFDictionaryKey="screenshot"),
    *when(attach(want_shot, "Dictionary Value"), [jpeg(shot_jpeg, attach(shot, "Latest Screenshots")), post_image(shot_jpeg, "screenshot")]),
    action("getvalueforkey", UUID=want_clip, WFInput=attach(reply, "Contents of URL"), WFDictionaryKey="image"),
    *when(attach(want_clip, "Dictionary Value"), [jpeg(clip_jpeg, attach(clip, "Clipboard")), post_image(clip_jpeg, "clipboard", UUID=clip_reply),
        action("setvariable", WFVariableName="Reply", WFInput=attach(clip_reply, "Contents of URL"))]),
    action("getvalueforkey", UUID=value, WFInput=attached(variable("Reply")), WFDictionaryKey="text"),
    *when(attach(value, "Dictionary Value"), [action("setclipboard", WFInput=attach(value, "Dictionary Value"))]),
    # "clip" is one address whose content goes to the clipboard, "album" a list saved to Photos, "notice" a message shown afterwards.
    action("getvalueforkey", UUID=one, WFInput=attached(variable("Reply")), WFDictionaryKey="clip"),
    *when(attach(one, "Dictionary Value"), [action("downloadurl", UUID=one_file, WFURL=token(one, "Dictionary Value"), WFHTTPMethod="GET", ShowHeaders=False),
        action("setclipboard", WFInput=attach(one_file, "Contents of URL"))]),
    action("getvalueforkey", UUID=many, WFInput=attached(variable("Reply")), WFDictionaryKey="album"),
    *when(attach(many, "Dictionary Value"), each(attach(many, "Dictionary Value"), [
        action("downloadurl", UUID=many_file, WFURL=string(variable("Repeat Item")), WFHTTPMethod="GET", ShowHeaders=False),
        action("savetocameraroll", WFInput=attach(many_file, "Contents of URL"))])),
    action("getvalueforkey", UUID=notice, WFInput=attached(variable("Reply")), WFDictionaryKey="notice"),
    *when(attach(notice, "Dictionary Value"), [action("notification", WFNotificationActionTitle="ClipShelf", WFNotificationActionBody=token(notice, "Dictionary Value"), WFNotificationActionSound=False)]),
]
shared = attached({"Type": "ExtensionInput"})
actions = [
    action("gettext", UUID=address, WFTextActionText=""),
    *when(shared, each(shared, [jpeg(share_jpeg, attached(variable("Repeat Item"))), post_image(share_jpeg, "share")]), exchange),
]
workflow = {
    "WFWorkflowMinimumClientVersion": 900, "WFWorkflowMinimumClientVersionString": "900", "WFWorkflowClientVersion": "2302.0.4",
    "WFWorkflowName": "ClipShelf", "WFWorkflowIcon": {"WFWorkflowIconStartColor": 463140863, "WFWorkflowIconGlyphNumber": 59511},
    "WFWorkflowTypes": ["ActionExtension"], "WFWorkflowInputContentItemClasses": ["WFImageContentItem"], "WFWorkflowOutputContentItemClasses": [],
    "WFWorkflowHasShortcutInputVariables": True, "WFWorkflowActions": actions,
    "WFWorkflowImportQuestions": [{"ActionIndex": 0, "Category": "Parameter", "ParameterKey": "WFTextActionText",
                                   "Text": "粘贴 ClipShelf 设置网页上的连接地址", "DefaultValue": ""}],
}
target = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else "ClipShelf-unsigned.shortcut")
target.write_bytes(plistlib.dumps(workflow, fmt=plistlib.FMT_BINARY))
print(target.resolve())
