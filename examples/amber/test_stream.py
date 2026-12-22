import io
import json
import tempfile
import unittest
from contextlib import redirect_stdout
from unittest.mock import patch

from PIL import ImageDraw

import check_edit as probe


HOST = 'studio.ambersearch.de'
LINK = f'![study](https://{HOST}/api/beta/amberai/images/study.png)'


class StreamTest(unittest.TestCase):
    def test_reference_requests(self):
        requests = []
        png = io.BytesIO()
        image = probe.reference()
        ImageDraw.Draw(image).rectangle((200, 400, 440, 640), 'blue')
        image.save(png, 'PNG')

        def call(host, key, path, body=None, content_type=None):
            if path == 'amberai/credits':
                return {'api_access': True, 'remaining': 1}
            if path == 'amberai/models':
                return {'data': [{'id': 'chat'}]}
            if path == 'files/upload?type=image':
                return {'type': 'image', 'id': 'source'}
            if path == 'amberai/images/study.png':
                return png.getvalue()
            self.assertEqual(path, 'amberai/chat/completions')
            payload = json.loads(body)
            requests.append(payload)
            if not payload['stream']:
                return {'choices': [{'message': {'content': LINK}}]}
            chunks = [{'choices': [{'delta': {'content': part}}]} for part in (LINK[:20], LINK[20:])]
            chunks.append({'choices': [{'delta': {}, 'finish_reason': 'stop'}], 'usage': {'credits': 0.1}})
            raw = ': heartbeat\r\n\r\n' + '\r\n\r\n'.join('data: ' + json.dumps(chunk) for chunk in chunks)
            return probe.read_events(raw.encode())

        for stream in (False, True):
            with tempfile.TemporaryDirectory() as folder, patch.object(probe.tempfile, 'mkdtemp', return_value=folder):
                with redirect_stdout(io.StringIO()) as log:
                    status = probe.run(HOST, 'test', 'chat', call, mode='reference', stream=stream, omit_tools=True)
                self.assertEqual(status, 0)
                self.assertNotIn(LINK, log.getvalue())
                if stream:
                    self.assertIn('Reported request credits: 0.1', log.getvalue())
        self.assertEqual(len(requests), 2)
        self.assertFalse(requests[0]['stream'])
        self.assertEqual(requests[1], dict(requests[0], stream=True))
        self.assertNotIn('tools', requests[0])
        self.assertEqual(requests[0]['metadata'], {'files': ['source']})

    def test_reject_other_links(self):
        for link in (LINK.replace(HOST, 'other.ambersearch.de'), LINK.replace('https:', 'http:'),
                     LINK.replace('study.png', '../study.png'), LINK.replace('study.png', 'study.png?token=abc')):
            self.assertIsNone(probe.generated_path(HOST, {'content': link}))

    def test_interrupted_stream(self):
        with redirect_stdout(io.StringIO()), self.assertRaisesRegex(ValueError, 'Incomplete'):
            probe.read_events(b'data: {"choices":[{"delta":{"content":"partial"}}]}\n\n')
