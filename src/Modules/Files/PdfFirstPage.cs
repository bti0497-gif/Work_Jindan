using System.Diagnostics;
using System.Windows.Media.Imaging;
using Jindan.Contracts;
using Jindan.Contracts.Drive;

namespace Jindan.Modules.Files;

internal static class PdfFirstPage
{
    // Use the same bundled Node, PDF.js and native canvas that the host already verifies at installation.
    const string RenderScript="""
        import { createCanvas } from '@napi-rs/canvas';
        import { getDocument } from 'pdfjs-dist/legacy/build/pdf.mjs';
        const chunks = [];
        let size = 0;
        for await (const chunk of process.stdin) {
          size += chunk.length;
          if (size > 64 * 1024 * 1024) process.exit(2);
          chunks.push(chunk);
        }
        const doc = await getDocument({data: new Uint8Array(Buffer.concat(chunks)), isEvalSupported: false,
          useSystemFonts: true, verbosity: 0}).promise;
        const page = await doc.getPage(1);
        const bounds = page.getViewport({scale: 1});
        const view = page.getViewport({scale: Math.min(520 / bounds.width, 680 / bounds.height)});
        const canvas = createCanvas(Math.max(1,Math.ceil(view.width)), Math.max(1,Math.ceil(view.height)));
        const ctx = canvas.getContext('2d');
        ctx.fillStyle = '#ffffff'; ctx.fillRect(0, 0, canvas.width, canvas.height);
        await page.render({canvasContext: ctx, viewport: view, background: '#ffffff'}).promise;
        process.stdout.write(canvas.toBuffer('image/png'));
        await doc.destroy();
        """;

    public static async Task<BitmapSource?> Render(IProjectWorkspace workspace,DriveEntry file,string engine,CancellationToken ct)
    {
        if(file.Size>64*1024*1024)return null;
        var start=new ProcessStartInfo(Path.Combine(engine,"runtime","node.exe")){
            WorkingDirectory=engine,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            ArgumentList={"--input-type=module","-e",RenderScript}
        };
        using var process=Process.Start(start)??throw new IOException();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        using var stop=timeout.Token.Register(()=>{try{if(!process.HasExited)process.Kill();}catch(InvalidOperationException){/* Already exited. */}});
        var errors=process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        using var image=new MemoryStream();
        var read=process.StandardOutput.BaseStream.CopyToAsync(image);
        try{
            await workspace.DownloadAsync(file.Id,process.StandardInput.BaseStream,timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);await Task.WhenAll(read,errors);
            if(process.ExitCode!=0)throw new InvalidDataException();
            image.Position=0;var bitmap=BitmapDecoder.Create(image,BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0];
            bitmap.Freeze();return bitmap;
        }finally{
            if(!process.HasExited){process.Kill();await process.WaitForExitAsync();}
            await Task.WhenAll(read,errors);
        }
    }
}
