"""Test image generation or editing on an amber tenant. See docs/architecture/amber-image-editing.md."""

import argparse
import base64
import binascii
import getpass
import http.client
import io
import json
import math
import os
from pathlib import Path
import re
import secrets
import sys
import tempfile
from urllib.parse import urlsplit
from uuid import UUID

from PIL import Image, ImageDraw

MAX_BYTES = 32 * 1024 * 1024
PROMPT = ("Edit the attached image. Change only the red shape to solid blue. "
          "Keep every other shape, colour, position, size, background and the original framing exactly as supplied. "
          "Return the edited image.")
PROMPTS = {
    'edit': PROMPT,
    'generate': ('Generate a square image with a single solid blue square centred on a plain white background. '
                 'Use the image generation tool to create the result.'),
    'reference': ('Generate a new image based on the attached reference image. Reproduce the composition exactly, '
                  'but replace the red shape with a blue one. Use the image generation tool to create the result.'),
}
LANDMARKS = [(186, 160, 'green'), (784, 244, 'orange'), (664, 832, 'purple')]


def tenant_host(origin):
    url = urlsplit(origin)
    if (url.scheme != 'https' or url.path not in ('', '/') or url.query or url.fragment
            or not re.fullmatch(r'[a-z0-9][a-z0-9-]*\.ambersearch\.de', url.netloc)):
        raise ValueError('Use the HTTPS tenant origin, for example https://studio.ambersearch.de.')
    return url.netloc


def request(host, key, path, body=None, content_type='application/json'):
    # One direct request. Redirects and retries could disclose a key or repeat a paid edit.
    client = http.client.HTTPSConnection(host, timeout=180)
    try:
        client.request('GET' if body is None else 'POST', '/api/beta/' + path, body,
                       {'Authorization': 'Bearer ' + key, 'Content-Type': content_type})
        response = client.getresponse()
        download = path.startswith('amberai/images/')
        if response.status not in (200, 201):
            label = 'Generated image' if download else path
            raise ValueError(f'{label} returned HTTP {response.status}.')
        chat = path.endswith('/completions')
        limit = MAX_BYTES if chat or download else 2 * 1024 * 1024
        raw = response.read(limit + 1)
        if len(raw) > limit:
            raise ValueError('Response too large.')
        mime = response.headers.get_content_type()
        if download and mime in ('image/png', 'image/jpeg', 'image/webp', 'image/gif'):
            return raw
        if chat and mime == 'text/event-stream':
            return read_events(raw)
        if download or mime != 'application/json':
            raise ValueError('Unexpected response type.')
        if chat:
            print('Response format: JSON')
        data = json.loads(raw)
        if not isinstance(data, dict):
            raise ValueError('Expected a JSON object.')
        return data
    finally:
        client.close()


def read_events(raw):
    # Amber ends with a finish reason and usage, without a required [DONE] marker.
    parts = []
    message = {}
    finish = usage = None
    count = other = 0
    for block in raw.decode('utf-8-sig').replace('\r\n', '\n').split('\n\n'):
        data = '\n'.join(line[5:].lstrip() for line in block.split('\n') if line.startswith('data:'))
        if not data or data == '[DONE]':
            continue
        count += 1
        if count > 20000:
            raise ValueError('Too many stream events.')
        event = json.loads(data)
        if not isinstance(event, dict) or 'error' in event:
            raise ValueError('Unexpected stream event or API error.')
        if event.get('usage'):
            usage = event['usage']
        choices = event.get('choices')
        if not choices:
            other += 1
            continue
        if not isinstance(choices, list) or len(choices) != 1 or not isinstance(choices[0], dict):
            raise ValueError('Unexpected stream choices.')
        choice = choices[0]
        finish = choice.get('finish_reason') or finish
        delta = choice.get('delta') or {}
        if not isinstance(delta, dict) or choice.get('index', 0) != 0:
            raise ValueError('Unexpected stream delta.')
        content = delta.get('content')
        if isinstance(content, str):
            parts.append(content)
        elif content is not None:
            raise ValueError('Unexpected streamed content format.')
        for field in ('tool_calls', 'function_call', 'refusal', 'images', 'image_url', 'files', 'attachments'):
            if delta.get(field):
                message[field] = delta[field]
    print('Stream events:', count, 'Without choices:', other)
    if not finish:
        raise ValueError('Incomplete stream. Check usage before retrying.')
    message['content'] = ''.join(parts)
    return {'choices': [{'message': message, 'finish_reason': finish}], 'usage': usage}


def generated_path(host, message):
    # Rebuild the documented path only. Never send credentials to a supplied URL.
    text = message.get('content')
    if not isinstance(text, str):
        return None
    prefix = 'https://' + host + '/api/beta/amberai/images/'
    match = re.search(r'!\[[^\]\n]{0,512}\]\(' + re.escape(prefix)
                      + r'([a-zA-Z0-9_-]{1,128}\.(?:png|jpe?g|webp|gif))\)', text)
    return 'amberai/images/' + match[1] if match else None


def decode_image(raw):
    try:
        with Image.open(io.BytesIO(raw), formats=['PNG', 'JPEG', 'WEBP', 'GIF']) as image:
            if image.width * image.height <= 16_777_216 and not getattr(image, 'is_animated', False):
                image.load()
                return image.convert('RGB')
    except (OSError, Image.DecompressionBombError):
        return None
    return None


def reference():
    image = Image.new('RGB', (1024, 1024), 'white')
    draw = ImageDraw.Draw(image)
    draw.ellipse((100, 74, 272, 246), '#209450')
    draw.polygon([(784, 100), (916, 326), (652, 326)], '#fb9e19')
    draw.rectangle((492, 784, 836, 880), '#863bd1')
    draw.rectangle((200, 400, 440, 640), '#e12324')
    return image


def upload_body(image):
    png = io.BytesIO()
    image.save(png, 'PNG')
    boundary = secrets.token_hex(24)
    start = (f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="study.png"\r\n'
             'Content-Type: image/png\r\n\r\n').encode()
    return start + png.getvalue() + f'\r\n--{boundary}--\r\n'.encode(), 'multipart/form-data; boundary=' + boundary


def result_image(message):
    # Only inspect returned assistant content. Tool arguments can contain an echo of the input.
    def inline(value):
        if isinstance(value, dict):
            for name in ('content', 'text', 'images', 'image_url', 'url', 'image', 'data', 'b64_json'):
                if name in value:
                    yield from inline(value[name])
        elif isinstance(value, list):
            for item in value:
                yield from inline(item)
        elif isinstance(value, str):
            match = re.search(r'data:image/(?:png|jpeg|webp);base64,([A-Za-z0-9+/=]+)', value)
            if match:
                yield match[1]
            elif value.startswith(('iVBORw0KGgo', '/9j/', 'UklGR')):
                yield value

    for encoded in inline(message):
        try:
            image = decode_image(base64.b64decode(encoded, validate=True))
            if image is not None:
                return image
        except binascii.Error:
            continue
    return None


def check_pixels(image):
    if image.width != image.height or image.width < 256:
        return False
    sample = image.resize((1024, 1024), Image.Resampling.BOX)
    for x, y, colour in LANDMARKS + [(320, 520, 'blue'), (820, 580, 'white')]:
        patch = sample.crop((x - 24, y - 24, x + 24, y + 24))
        r, g, b = patch.resize((1, 1), Image.Resampling.BOX).getpixel((0, 0))
        if not {'blue': b > max(r, g) + 60, 'green': g > max(r, b) + 35,
                'orange': r > g + 35 and g > b + 50, 'purple': b > r + 25 and r > g + 35,
                'white': min(r, g, b) > 225}[colour]:
            return False
    return True


def describe_reply(reply, choice, message):
    # Report only known signals. A link can contain a signed token.
    reason = choice.get('finish_reason')
    if reason not in ('stop', 'length', 'content_filter', 'tool_calls', 'function_call'):
        reason = 'unknown'
    print('Finish reason:', reason)
    print('Returned tool calls:', bool(message.get('tool_calls') or message.get('function_call')))
    print('Refusal field:', bool(message.get('refusal')))
    content = message.get('content')
    parts = content if isinstance(content, list) else [content]
    fields = ('files', 'attachments', 'images', 'file_id', 'image_url', 'image', 'url', 'b64_json')
    for location, objects in [('reply', [reply]), ('choice', [choice]), ('message', [message]), ('content', parts)]:
        found = [k for k in fields if any(isinstance(obj, dict) and obj.get(k) for obj in objects)]
        if found:
            print('Media fields in', location, ', '.join(found))
    texts = []
    for part in parts:
        value = part.get('text') if isinstance(part, dict) else part
        if isinstance(value, str) and value.strip():
            texts.append(value)
    print('Text characters:', sum(map(len, texts)))
    print('Link in text:', any(re.search(r'https?://|sandbox:|\]\(', text, re.I) for text in texts))
    return texts


def agent_uuid(value):
    try:
        parsed = UUID(value)
    except ValueError:
        raise ValueError('Enter the saved Amber agent UUID.') from None
    if str(parsed) != value.lower() or not parsed.int:
        raise ValueError('Enter the saved Amber agent UUID.')
    return str(parsed)


def run(host, key, model, call=request, *, show_text=False, agent_id=None, mode='edit',
        omit_tools=False, stream=False):
    if omit_tools and agent_id is not None:
        raise ValueError('Omit the saved configuration when testing default tools.')
    prompt = PROMPTS[mode]
    if agent_id is not None:
        agent_id = agent_uuid(agent_id)
        if not model:
            raise ValueError('An agent request also requires a chat model ID.')
    credits = call(host, key, 'amberai/credits')
    if credits.get('api_access') is not True:
        raise ValueError('The tenant has not enabled API access.')
    models = call(host, key, 'amberai/models').get('data')
    if not isinstance(models, list):
        raise ValueError('Missing model list.')
    ids = [row['id'] for row in models if isinstance(row, dict) and isinstance(row.get('id'), str)]
    remaining = credits.get('remaining')
    if type(remaining) not in (int, float) or not math.isfinite(remaining):
        raise ValueError('Missing or invalid API credits.')
    if not model:
        print('Remaining API credits:', remaining)
        print('Available chat model IDs:', json.dumps(ids))
        return 0
    if model not in ids:
        raise ValueError('Choose an exact chat model ID from discovery.')
    if remaining <= 0:
        raise ValueError('No available API credits confirmed.')
    metadata = {}
    source = None
    if mode != 'generate':
        source = reference()
        upload = call(host, key, 'files/upload?type=image', *upload_body(source))
        if upload.get('type') != 'image' or not isinstance(upload.get('id'), str) or not upload['id']:
            raise ValueError('The upload did not return an image ID.')
        metadata['files'] = [upload['id']]
    payload = {'model': model, 'stream': stream, 'messages': [{'role': 'user', 'content': prompt}],
               'metadata': metadata}
    # Amber validates the chat model ID, then uses the saved model and tools.
    if agent_id:
        metadata['agent_id'] = agent_id
    elif not omit_tools:
        payload['tools'] = [{'type': 'function', 'function': {'name': 'imageGeneration'}}]
    print('Submitting one image request. Check usage before repeating an interrupted request.', flush=True)
    reply = call(host, key, 'amberai/chat/completions', json.dumps(payload).encode())
    usage = reply.get('usage')
    if isinstance(usage, dict) and type(usage.get('credits')) in (float, int):
        print('Reported request credits:', usage['credits'])
    choices = reply.get('choices')
    if not isinstance(choices, list) or len(choices) != 1 or not isinstance(choices[0], dict):
        raise ValueError('Expected a single chat choice. Image editing remains unverified.')
    message = choices[0].get('message')
    if not isinstance(message, dict):
        raise ValueError('Missing assistant message.')
    result = result_image(message)
    if result is None:
        path = generated_path(host, message)
        if path:
            print('Downloading one generated image from the same tenant.')
            result = decode_image(call(host, key, path))
    if result is None:
        print('No decodable image.')
        texts = describe_reply(reply, choices[0], message)
        if show_text and texts and sys.stderr.isatty():
            preview = ' '.join(texts).replace(key, '[key]')
            preview = re.sub(r'(?:https?://|sandbox:|data:)\S+|\S{48,}', '[omitted]', preview, flags=re.I)
            print('Private reply excerpt (do not share):', ascii(preview[:600]), file=sys.stderr)
        return 2
    folder = Path(tempfile.mkdtemp(prefix='visoloom-amber-'))
    result.save(folder / 'result.png')
    if source is None:
        print('Image received. Inspect result.png for a blue square on white in', folder)
        return 0
    source.save(folder / 'source.png')
    print('Compare source.png and result.png in', folder)
    if not check_pixels(result):
        print('Colour or landmark check failed. Inspect the pair.')
        return 2
    print('Colour and landmark samples passed. Inspect all edges and framing before accepting the edit.')
    return 0


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('tenant')
    tests = parser.add_mutually_exclusive_group()
    tests.add_argument('--generate', metavar='CHAT_MODEL_ID', help='Request one potentially billable image without uploading a file.')
    tests.add_argument('--reference', metavar='CHAT_MODEL_ID', help='Upload the synthetic PNG and request one potentially billable generation.')
    tests.add_argument('--edit', metavar='CHAT_MODEL_ID', help='Upload the synthetic PNG and request one potentially billable edit.')
    parser.add_argument('--show-text', action='store_true', help='Show a private assistant reply excerpt in the terminal if no image is decoded.')
    parser.add_argument('--agent', metavar='UUID', help='Use a saved Amber agent and its configured tools for this request.')
    parser.add_argument('--omit-tools', action='store_true', help='Leave tool selection to Amber without a saved configuration.')
    parser.add_argument('--stream', action='store_true', help='Request a server-sent event stream.')
    args = parser.parse_args()
    mode = next((name for name in PROMPTS if getattr(args, name) is not None), 'edit')
    model = getattr(args, mode)
    if args.agent is not None and not model:
        parser.error('--agent requires --edit, --generate or --reference')
    try:
        host = tenant_host(args.tenant)
        token = os.environ.get('AMBER_API_KEY') or getpass.getpass('Amber API key: ')
        if not token or not token.isascii() or not token.isprintable() or any(c.isspace() for c in token):
            raise ValueError('Invalid key format.')
        sys.exit(run(host, token, model, show_text=args.show_text, agent_id=args.agent,
                     mode=mode, omit_tools=args.omit_tools, stream=args.stream))
    except (OSError, EOFError, OverflowError, http.client.HTTPException, json.JSONDecodeError, UnicodeError, RecursionError):
        sys.exit('Connection, response or file error. Check tenant access and usage before retrying.')
    except ValueError as error:
        sys.exit(str(error))
