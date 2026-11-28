using System.Diagnostics;
using System.Windows.Media.Imaging;
using Jindan.Contracts;
using Jindan.Contracts.Drive;

namespace Jindan.Modules.Files;

internal sealed class ExplorerDocumentPreview
{
    // Use the same bundled Node, PDF.js and native canvas that the host already verifies at installation.
    const string PdfScript="""
        import { createCanvas } from '@napi-rs/canvas';
        import { getDocument } from 'pdfjs-dist/legacy/build/pdf.mjs';
        const doc = await getDocument({data: input, isEvalSupported: false,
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

    const string InputScript="""
        const chunks = [];
        let size = 0;
        for await (const chunk of process.stdin) {
          size += chunk.length;
          if (size > 64 * 1024 * 1024) process.exit(2);
          chunks.push(chunk);
        }
        const input = new Uint8Array(Buffer.concat(chunks));
        """;
    const string CadScript="""
        import {renderNodeCad} from './src/Jindan.Report.Worker/node-cad.mjs';
        const result = await renderNodeCad('preview.' + process.argv[1], input);
        process.stdout.write(result.bytes);
        """;

    // Scope to the current project window. Without a revision timestamp always fetch fresh bytes.
    readonly Dictionary<(string Id,DateTimeOffset? Modified,long Size,string Format),BitmapSource> cache=new();
    public static string? Format(DriveEntry file)
    {
        if(file.IsFolder)return null;
        return Path.GetExtension(file.Name).ToLowerInvariant() switch{
            ".dwg"=>"dwg",".dxf"=>"dxf",".pdf"=>"pdf",_=>file.MimeType=="application/pdf"?"pdf":null};
    }
    public async Task<BitmapSource?> Render(IProjectWorkspace workspace,DriveEntry file,string engine,string format,CancellationToken ct)
    {
        if(file.Size>64L*1024*1024)return null;
        var key=(file.Id,file.ModifiedTime,file.Size,format);
        if(cache.TryGetValue(key,out var cached))return cached;
        var bitmap=await Task.Run(()=>RenderWorker(workspace,file,engine,format,ct),ct);
        ct.ThrowIfCancellationRequested();
        if(file.ModifiedTime is not null && file.ModifiedTime!=DateTimeOffset.UnixEpoch){
            if(cache.Count>=4)cache.Remove(cache.Keys.First());
            cache[key]=bitmap;
        }
        return bitmap;
    }
    static async Task<BitmapSource> RenderWorker(IProjectWorkspace workspace,DriveEntry file,string engine,string format,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var start=new ProcessStartInfo(Path.Combine(engine,"runtime","node.exe")){
            WorkingDirectory=engine,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            ArgumentList={"--input-type=module","-e",InputScript+"\n"+(format=="pdf"?PdfScript:CadScript),format}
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
