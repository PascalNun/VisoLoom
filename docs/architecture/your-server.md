# Render on your server

Use **Your server** when a studio workstation, office server or a machine at home runs the image models. In Rhino, open **VisoLoom → Settings → Your server → Add server…**. Enter the server’s HTTPS address and access token. **Check connection** reads compatible image-editing models and saves your connection. Then open **Model → Your server** in the Render panel, select a model, preview the Rhino view and click **Render view**.

The preview and full prompt are prepared in Rhino. Rendering sends the prepared image, prompt and the framing information needed by the VisoLoom protocol. Layer and material names, object and block metadata, and the Rhino file stay on your computer. The result and the original capture are saved using your project’s normal image-saving settings. Save the Rhino file to remember the model and server identity. A colleague opening that file needs their own connection to the same HTTPS address.

## Run the VisoLoom server

Prepare the model installations on the rendering machine using the [engine setup](../../engine/README.md). The host serves the compatible models that pass its setup check. VisoLoom can also connect to another implementation of the [VisoLoom v1 protocol](local-server-protocol.md) that offers prepared image editing. Connections operate at a single HTTPS origin.

Build or publish the host from this repository on the server machine.

```sh
dotnet publish server/VisoLoom.ReferenceServer -c Release -o server-build
```

Set these values in the host’s service environment. Use a certificate trusted by the Rhino computers, with a name matching the address they enter.

| Environment variable | Value |
| --- | --- |
| `VISOLOOM_SERVER_ORIGIN` | HTTPS address, including the port when it differs from 443. For example, `https://render.studio.example:5443`. |
| `VISOLOOM_SERVER_BIND_ADDRESS` | Literal IP of the host’s local interface for that network, such as its LAN or VPN interface. |
| `VISOLOOM_SERVER_CERTIFICATE` | Absolute path to a PKCS#12 (`.pfx`) certificate containing the server’s private key and certificate chain. |
| `VISOLOOM_SERVER_CERTIFICATE_PASSWORD` | Certificate password, when required. |
| `VISOLOOM_REFERENCE_TOKEN` | A random access token of at least 32 characters. Generate one with `openssl rand -hex 32` or your credential manager. |
| `VISOLOOM_ENGINE_CONFIG` | Absolute path to the prepared engine’s private `connection.json`. |
| `VISOLOOM_REFERENCE_STORAGE` | Private folder for jobs, input images, prompts and outputs. Completed jobs are retained for 24 hours by default. |

Start `dotnet server-build/VisoLoom.ReferenceServer.dll` with those settings. The intended first deployment is a managed studio network or private VPN. The host uses one shared access token and a bounded queue. Give the token to authorized users only and restrict access to their network. Restart the service with a new token to rotate it. Keep development auto-connect disabled on this standalone host.

The local engine launched by Rhino keeps its existing loopback connection. It remains independent of any server configured in **Your server**.
