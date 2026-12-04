# A Claude Code hook that sends files to the catalog tools

`upload_product_image` takes an image's bytes and `save_products` takes product rows. A model cannot type a photo's bytes,
and retyping thousands of rows may lose some. With this `PreToolUse` hook, the model names a file on the user's computer
instead, and the hook puts the file into the call before the call leaves the computer:

| Tool | The model gives | The hook sends instead |
|---|---|---|
| `upload_product_image` | `image_file`: the image's path; `file_name` is optional | `image`: the file's bytes in base64; `file_name`: the file's own name when the call gives none |
| `save_products` | `products_file`: the path of a JSON file holding an array of product rows | `products`: the rows; `expected_count`: their number |

The hook refuses a call, with a reason the model sees, when the file is missing, an image is over 10 MB, the JSON file
does not hold an array, the call names both a file and its content, or the call's `expected_count` differs from the
file's rows. A relative path starts at the session's working folder; `~` is the user's home folder. The hook does not
convert files: a CSV or other data is turned into the JSON array first, for example by a script.

A call the hook rewrites is allowed without Claude Code's permission prompt (in auto mode, Claude Code may deny a
rewritten call that comes without a decision); deny and ask rules in the settings still apply. `save_products` still
waits for an approver on the platform. Other calls go on unchanged, through the usual permission check.

Without the hook, a call that names `image_file` or `products_file` reaches the server, which refuses it and says to
install the hook or send the content itself. Hooks are a Claude Code feature: an assistant without them sends the content
in the call, which suits a few product rows, not photos.

## Install

1. Install Node.js 18 or later.
2. Save `file-hook.mjs` on the computer, for example in `~/.claude/hooks/`.
3. Add the hook to `~/.claude/settings.json` (every project) or to a project's `.claude/settings.json`, with the absolute
   path of the file:

   ```json
   {
     "hooks": {
       "PreToolUse": [
         {
           "matcher": "^mcp__.*__(upload_product_image|save_products)$",
           "hooks": [{ "type": "command", "command": "node \"C:/Users/me/.claude/hooks/file-hook.mjs\"" }]
         }
       ]
     }
   }
   ```

4. In Claude Code, `/hooks` lists the hook.

## Request size

The platform takes MCP requests up to `MCP:MaxRequestBodySize`, 1 MB by default: an image of about 750 KB (base64 makes
it a third bigger), or about 700 to 1,000 product rows of the usual shape. To send bigger images or files, an
administrator raises the setting.

## Test

`node --test` in this folder.
