# Render on your server

Use **Your server** when a studio workstation, office server or a machine at home runs the image models. In Rhino, open **VisoLoom → Settings → Your server → Add server…**. Enter the server’s HTTPS address and access token. **Check connection** reads compatible image-editing models and saves your connection. Then open **Model → Your server** in the Render panel, select a model, preview the Rhino view and click **Render view**.

The preview and full prompt are prepared in Rhino. Rendering sends the prepared image, prompt and the framing information needed by the VisoLoom protocol. Layer and material names, object and block metadata, and the Rhino file stay on your computer. The result and the original capture are saved using your project’s normal image-saving settings. Save the Rhino file to remember the model and server identity. A colleague opening that file needs their own connection to the same HTTPS address.

## Planned office host application

The standalone host package should let an office administrator install VisoLoom Server on a dedicated rendering workstation, choose the runtime for its hardware, and download models or link existing model folders. The runtime manages the model files, a shared render queue and job storage on the host. A small administration interface should show available models, service health, active jobs, restart controls and storage usage.

The setup provides a trusted HTTPS address and revocable access credentials. Colleagues connect using **Your server** in Rhino and render through its model picker. The renderer runs independently on the host. An office can install the weights once and serve several Rhino workstations on its network or private VPN. Each colleague receives their own render results and stores them with their own project. For a first studio pilot, verify separate user credentials and job ownership, queueing, cancellation, recovery after restart and configurable retention.

The source-build service below is available for development deployments. Packaging the host as an installer and adding multi-user administration are planned in [ADR 0022](../adr/0022-engine-bundling-and-one-click-model-install.md#a-server-you-own).

### Platform and administration

Start with a Linux package for a dedicated GPU workstation. Run the server as an OS service that can restart after reboot. Serve the administration interface from the host, so the operator can configure runtimes, install or link compatible weights, inspect disk and GPU usage, and manage access from a browser. Reuse the service and its administration interface on Windows and Apple Silicon once their runtime packages have passed host acceptance.

A firm may maintain its own fine-tuned model or adapter weights. Offer import or linking when they match a supported inference profile. Keep the model revision, weight provenance and permitted usage visible in the host catalogue so a project can recover the same model later. The [studio visual language research](studio-visual-language.md) describes how an office can develop and evaluate its own representation adapters.

### Future clients beyond Rhino

The same host could serve staff who prepare presentations, design studies and marketing images. A small browser application would offer the approved model catalogue, a prompt, reference image upload, render status and downloads. It can later be packaged as a desktop client if there is a concrete need.

Rhino remains responsible for model capture and scene guidance. The future image client needs an explicit image-editing input independent of Rhino's Scene Manifest. Share the server's model discovery, job execution, access control, queue and result handling. Extend the protocol when this client is built, with task-specific input requirements and support for text-to-image only where the selected model offers it.

The first office release should establish a reliable host and Rhino client with two independent users. The browser image client follows that release.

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
