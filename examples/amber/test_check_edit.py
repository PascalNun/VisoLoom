import base64
import io
import json
import tempfile
import unittest
from contextlib import redirect_stdout
from pathlib import Path
from unittest.mock import patch

from PIL import ImageDraw

import check_edit as probe


class AmberCheck(unittest.TestCase):
    def test_tenant(self):
        self.assertEqual(probe.tenant_host('https://studio.ambersearch.de/'), 'studio.ambersearch.de')
        for origin in ('http://studio.ambersearch.de', 'https://studio.ambersearch.de.example.org',
                       'https://key@studio.ambersearch.de', 'https://studio.ambersearch.de/api'):
            with self.assertRaises(ValueError):
                probe.tenant_host(origin)

    def test_discovery_and_credit_guard(self):
        paths = []
        remaining = 0

        def call(host, key, path):
            paths.append(path)
            if path == 'amberai/credits':
                return {'api_access': True, 'remaining': remaining}
            return {'data': [{'id': 'chat'}]}

        with redirect_stdout(io.StringIO()):
            self.assertEqual(probe.run('tenant', 'key', None, call), 0)
        self.assertEqual(paths, ['amberai/credits', 'amberai/models'])
        with self.assertRaisesRegex(ValueError, 'credits'):
            probe.run('tenant', 'key', 'chat', call)
        with self.assertRaisesRegex(ValueError, 'exact'):
            probe.run('tenant', 'key', 'other', call)

        for remaining in (True, None, float('nan'), -1):
            with self.assertRaisesRegex(ValueError, 'credits'):
                probe.run('tenant', 'key', 'chat', call)

    def test_reply_summary_keeps_text_and_links_private(self):
        message = {'content': [{'text': 'private-message https://example.org/private-token'},
                               {'file_id': 'private-id'}]}
        with redirect_stdout(io.StringIO()) as log:
            probe.describe_reply({'attachments': ['private-file']}, {'finish_reason': 'stop'}, message)
        summary = log.getvalue()
        self.assertIn('Finish reason: stop', summary)
        self.assertIn('Link in text: True', summary)
        self.assertIn('Media fields in reply attachments', summary)
        self.assertIn('Media fields in content file_id', summary)
        self.assertNotIn('private', summary)

    def test_saved_agent(self):
        agent = '12345678-1234-4123-8123-123456789abc'
        calls = []

        def call(host, key, path, body=None, content_type=None):
            calls.append(path)
            if path == 'amberai/credits':
                return {'api_access': True, 'remaining': 1}
            if path == 'amberai/models':
                return {'data': [{'id': 'chat'}]}
            if path == 'files/upload?type=image':
                return {'type': 'image', 'id': 'source'}
            payload = json.loads(body)
            self.assertEqual(payload['model'], 'chat')
            expected = {'agent_id': agent}
            if mode != 'generate':
                expected['files'] = ['source']
            self.assertEqual(payload['metadata'], expected)
            self.assertEqual(payload['messages'], [{'role': 'user', 'content': probe.PROMPTS[mode]}])
            self.assertNotIn('tools', payload)
            return {'choices': [{'message': {'content': 'Unavailable'}}]}

        for invalid in ('', 'VisoLoom', 'https://example.org/' + agent):
            with self.assertRaises(ValueError):
                probe.run('tenant', 'key', 'chat', call, agent_id=invalid)
        self.assertEqual(calls, [])
        for mode in ('generate', 'reference', 'edit'):
            calls.clear()
            with redirect_stdout(io.StringIO()) as log:
                code = probe.run('tenant', 'key', 'chat', call, agent_id=agent, mode=mode)
            self.assertEqual(code, 2)
            self.assertEqual(calls.count('files/upload?type=image'), int(mode != 'generate'))
            self.assertEqual(calls.count('amberai/chat/completions'), 1)
            self.assertNotIn(agent, log.getvalue())

    def test_generation_without_source(self):
        image = io.BytesIO()
        probe.reference().save(image, 'PNG')
        replies = {
            'amberai/credits': {'api_access': True, 'remaining': 1},
            'amberai/models': {'data': [{'id': 'chat'}]},
            'amberai/chat/completions': {'choices': [{'message': {'images': [base64.b64encode(image.getvalue()).decode()]}}]},
        }
        with tempfile.TemporaryDirectory() as folder, patch.object(probe.tempfile, 'mkdtemp', return_value=folder):
            with redirect_stdout(io.StringIO()):
                code = probe.run('tenant', 'key', 'chat', lambda h, k, path, *args: replies[path], mode='generate')
            self.assertEqual(code, 0)
            self.assertTrue((Path(folder) / 'result.png').exists())
            self.assertFalse((Path(folder) / 'source.png').exists())

    def test_edit(self):
        def encode(image):
            buffer = io.BytesIO()
            image.save(buffer, 'PNG')
            return 'data:image/png;base64,' + base64.b64encode(buffer.getvalue()).decode()

        source = probe.reference()
        edited = source.copy()
        draw = ImageDraw.Draw(edited)
        draw.rectangle((200, 400, 440, 640), 'blue')
        unrelated = edited.copy()
        ImageDraw.Draw(unrelated).rectangle((0, 0, 300, 300), 'white')
        for message, expected in [
            ({'content': 'Created the image.'}, 2),
            ({'tool_calls': [{'function': {'arguments': encode(edited)}}]}, 2),
            ({'images': [{'url': 'https://example.org/result'}]}, 2),
            ({'content': [{'type': 'text', 'text': encode(edited)}]}, 0),
            ({'content': encode(source)}, 2),
            ({'content': encode(unrelated)}, 2),
            ({'images': [{'image_url': {'url': encode(edited)}}]}, 0),
        ]:
            paths = []

            def call(host, key, path, body=None, content_type=None):
                paths.append(path)
                if path == 'amberai/credits':
                    return {'api_access': True, 'remaining': 10}
                if path == 'amberai/models':
                    return {'data': [{'id': 'chat'}]}
                if path == 'files/upload?type=image':
                    self.assertIn(b'name="file"', body)
                    self.assertIn(b'\x89PNG', body)
                    return {'type': 'image', 'id': 'private-id'}
                self.assertEqual(path, 'amberai/chat/completions')
                payload = json.loads(body)
                self.assertEqual(payload['metadata']['files'], ['private-id'])
                self.assertEqual(payload['tools'][0]['function']['name'], 'imageGeneration')
                return {'choices': [{'message': message}]}

            with tempfile.TemporaryDirectory() as folder, patch.object(probe.tempfile, 'mkdtemp', return_value=folder):
                with redirect_stdout(io.StringIO()) as log:
                    self.assertEqual(probe.run('tenant', 'private-key', 'chat', call), expected)
                self.assertEqual(paths.count('amberai/chat/completions'), 1)
                self.assertNotIn('private-', log.getvalue())
                if expected == 0:
                    self.assertTrue((Path(folder) / 'result.png').exists())


if __name__ == '__main__':
    unittest.main()
