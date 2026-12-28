using System.Security.Cryptography;
using System.Text.Json;
using YooAsset;

try
{
    using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    if (args is ["keygen", var privateFile, var publicFile])
    {
        if (File.Exists(privateFile) || File.Exists(publicFile)) throw new IOException("Key files already exist.");
        using (var file = new StreamWriter(new FileStream(privateFile, FileMode.CreateNew)))
            file.Write(signer.ExportPkcs8PrivateKeyPem());
        using (var file = new StreamWriter(new FileStream(publicFile, FileMode.CreateNew)))
            file.Write(signer.ExportSubjectPublicKeyInfoPem());
        Console.WriteLine("Keys created. Keep the private key outside the project and server.");
        return 0;
    }
    if (args is not ["build" or "publish", var package, var platform, var number, var source, var output, var key])
        throw new ArgumentException("keygen <private.pem> <public.pem> | build|publish <package> <platform> <version> <source> <output> <private.pem>");
    signer.ImportFromPem(File.ReadAllText(key));
    var files = new List<ContentFile>();
    if (args[0] == "publish")
    {
        var data = File.ReadAllBytes(Path.Combine(source,"catalog.json"));
        var catalog = AssetCatalog.Parse(data);
        if (catalog.Package != package || catalog.Platform != platform || catalog.Version != int.Parse(number))
            throw new InvalidDataException("Catalog package, version or platform mismatch");
        files.Add(new ContentFile("catalog.json", data.Length, Convert.ToHexString(SHA256.HashData(data))));
        var bundles = catalog.Bundles.ToDictionary(b => b.Name);
        foreach (var b in catalog.Bundles)
            files.Add(new ContentFile(b.File,b.Size,b.Sha256) { Tags = b.Tags, Dependencies = b.Requires.Select(n => bundles[n].File).ToArray() });
    }
    else foreach (var path in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
    {
        if (Path.GetExtension(path).Equals(".pck", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Use publish with a verified catalog for trusted PCKs.");
        var relative = Path.GetRelativePath(source, path).Replace('\\', '/');
        using var stream = File.OpenRead(path);
        files.Add(new(relative, stream.Length, Convert.ToHexString(SHA256.HashData(stream))));
    }
    var manifest = new PackageManifest(package, platform, int.Parse(number), files.ToArray());
    PackageUpdates.Validate(manifest);
    var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest);
    var signed = new SignedManifest(bytes, signer.SignData(bytes, HashAlgorithmName.SHA256));
    var latest = Path.Combine(output, "latest.json");
    if (File.Exists(latest))
    {
        var old = JsonSerializer.Deserialize<SignedManifest>(File.ReadAllBytes(latest))!;
        if (!signer.VerifyData(old.Payload, old.Signature, HashAlgorithmName.SHA256))
            throw new InvalidDataException("Existing feed has a different signing key or a damaged signature.");
        var prior = JsonSerializer.Deserialize<PackageManifest>(old.Payload)!;
        if (prior.Package != package || prior.Platform != platform || prior.Version > manifest.Version ||
            prior.Version == manifest.Version && !old.Payload.SequenceEqual(bytes))
            throw new InvalidDataException("Use the same package and platform and increment the version for every change.");
    }
    Directory.CreateDirectory(Path.Combine(output, "blobs"));
    foreach (var item in files)
    {
        var target = Path.Combine(output,"blobs",item.Blob);
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(Path.Combine(source,item.Path), temp);
            using (var check = File.OpenRead(temp))
                if (check.Length != item.Size || Convert.ToHexString(SHA256.HashData(check)) != item.Sha256)
                    throw new IOException($"Source changed during build: {item.Path}");
            File.Move(temp, target, true);
        }
        finally { File.Delete(temp); }
    }
    PackageUpdates.WriteAtomic(latest, JsonSerializer.SerializeToUtf8Bytes(signed));
    Console.WriteLine($"{package} {platform} v{number} OK ({files.Count} files)");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
