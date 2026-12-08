// Build-time tool, run by IronSoftware.Drawing.Common.csproj on the net462 build only.
//
// Why: on .NET Framework, SixLabors.ImageSharp is a compile-time-only reference of IronSoftware.Drawing.Common.
// The public ImageSharpLoader.Load<TPixel> overloads are declared "where TPixel : unmanaged, IPixel<TPixel>", and
// the .NET Framework type loader resolves the types in generic-parameter constraints when it loads a type. So
// without ImageSharp installed, loading ImageSharpLoader (and so Assembly.GetTypes() on this assembly) would throw.
// Leaving the overloads out instead breaks binary compatibility: libraries compiled against the netstandard2.0
// build call them and would get MissingMethodException.
//
// Constraints are not part of a method's signature: callers bind by name, generic arity, parameter types and
// return type. So this tool removes the ImageSharp interface constraint from those overloads in the compiled
// assembly (it now points at System.Object, which constrains nothing), keeps the "unmanaged" (value type)
// constraint, and strong-name signs the assembly again with the project's key. The type then loads without
// ImageSharp, and the overloads work exactly as before when the caller has ImageSharp: the runtime still checks
// ImageSharp's own constraints when Image<TPixel> and Image.Load<TPixel> are instantiated.
//
// Safety checks, each of which fails the build:
// - re-signing the untouched assembly must reproduce the compiler's strong-name signature byte for byte;
// - no other generic parameter in the assembly may have an ImageSharp constraint (it would break type loading);
// - no type may have an ImageSharp base type, interface or field (type loading resolves those too; a lambda that
//   captures an ImageSharp value shows up here as a field of its compiler-generated closure class);
// - nothing may be left to strip once the assembly has been processed (the tool is idempotent).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

// Usage: StripImageSharpConstraints <assembly> <key.snk>
public static class StripImageSharpConstraints
{
    private const string ImageSharpAssembly = "SixLabors.ImageSharp";
    private const string LoaderNamespace = "IronSoftware.Drawing";
    private const string LoaderType = "ImageSharpLoader";

    public static int Main(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("usage: StripImageSharpConstraints <assembly> <key.snk>");
            return 2;
        }

        string assemblyPath = args[0];
        try
        {
            byte[] image = File.ReadAllBytes(assemblyPath);
            int stripped = ConstraintStripper.Strip(image, File.ReadAllBytes(args[1]));
            if (stripped > 0)
            {
                File.WriteAllBytes(assemblyPath, image);
            }

            Console.WriteLine("StripImageSharpConstraints: {0}: patched {1} ImageSharp constraint(s) and cast(s) in {2}.Load<TPixel>{3}.", Path.GetFileName(assemblyPath), stripped, LoaderType, stripped > 0 ? " and re-signed" : " (already processed)");
            return 0;
        }
        catch (Exception e)
        {
            // MSBuild's canonical error format, so the Exec task reports it as a build error.
            Console.Error.WriteLine("{0}: error ISD0001: StripImageSharpConstraints: {1}", assemblyPath, e.Message);
            return 1;
        }
    }

    private static class ConstraintStripper
    {
        // Patches image in place and returns the number of constraints removed (0: nothing written).
        public static int Strip(byte[] image, byte[] keyBlob)
        {
            var patches = new List<int>(); // file offsets of the Constraint column to point at System.Object
            int objectToken;
            int codedIndexSize;
            SigningLayout layout;
            List<int> casts; // file offsets of "castclass Image<!!0>" right before the final "ret"

            using (var pe = new PEReader(new MemoryStream(image, false)))
            {
                MetadataReader md = pe.GetMetadataReader();
                PEHeaders headers = pe.PEHeaders;
                layout = SigningLayout.Read(md, headers);

                objectToken = FindSystemObject(md);
                int ownerSize = md.GetTableRowCount(TableIndex.GenericParam) > ushort.MaxValue ? 4 : 2;
                codedIndexSize = md.GetTableRowSize(TableIndex.GenericParamConstraint) - ownerSize;
                int tableStart = headers.MetadataStartOffset + md.GetTableMetadataOffset(TableIndex.GenericParamConstraint);
                int rowSize = md.GetTableRowSize(TableIndex.GenericParamConstraint);

                foreach (GenericParameterConstraintHandle handle in AllConstraints(md))
                {
                    GenericParameterConstraint constraint = md.GetGenericParameterConstraint(handle);
                    if (!IsImageSharpType(md, constraint.Type))
                    {
                        continue;
                    }

                    GenericParameter parameter = md.GetGenericParameter(constraint.Parameter);
                    if (!IsLoaderMethod(md, parameter.Parent))
                    {
                        throw new InvalidOperationException(string.Format(
                            "generic parameter '{0}' of {1} has a SixLabors.ImageSharp constraint. On .NET Framework that makes the type fail to load without ImageSharp; use a non-generic helper instead.",
                            md.GetString(parameter.Name), Describe(md, parameter.Parent)));
                    }

                    int row = MetadataTokens.GetRowNumber(handle);
                    patches.Add(tableStart + ((row - 1) * rowSize) + ownerSize);
                }

                CheckTypeLayouts(md);
                casts = FindReturnCasts(pe, md);
                if (patches.Count > 0 && casts.Count == 0)
                {
                    throw new InvalidOperationException(LoaderType + ".Load<TPixel>(byte[]) must return \"(Image<TPixel>)LoadAs(...)\" on .NET Framework (call LoadAs + castclass), see ImageSharpLoader.cs.");
                }

                // The compiler's signature must be reproducible, otherwise the hashing below is not what the
                // runtime verifies and re-signing would produce an assembly that fails strong-name validation.
                byte[] expected = Sign(image, keyBlob, layout);
                if (!expected.SequenceEqual(image.Skip(layout.SignatureOffset).Take(layout.SignatureSize)))
                {
                    throw new InvalidOperationException("re-signing the unmodified assembly does not reproduce its strong-name signature (wrong key file?).");
                }
            }

            if (patches.Count == 0 && casts.Count == 0)
            {
                return 0;
            }

            // Without the constraint, the .NET Framework JIT rejects "castclass Image<TPixel>" (TypeLoadException:
            // TPixel violates the constraint of Image<TPixel>), and C# cannot return the object without it. The
            // reflection call already returns an Image<TPixel>, so the cast is replaced with nops.
            foreach (int offset in casts)
            {
                for (int i = 0; i < 5; i++)
                {
                    image[offset + i] = 0x00; // nop
                }
            }

            // TypeDefOrRef coded index: (row << 2) | 1 for a TypeRef.
            uint coded = ((uint)MetadataTokens.GetRowNumber(MetadataTokens.TypeReferenceHandle(objectToken)) << 2) | 1;
            foreach (int offset in patches)
            {
                if (codedIndexSize == 2)
                {
                    if (coded > ushort.MaxValue)
                    {
                        throw new InvalidOperationException("System.Object TypeRef index does not fit the coded index.");
                    }

                    image[offset] = (byte)coded;
                    image[offset + 1] = (byte)(coded >> 8);
                }
                else
                {
                    image[offset] = (byte)coded;
                    image[offset + 1] = (byte)(coded >> 8);
                    image[offset + 2] = (byte)(coded >> 16);
                    image[offset + 3] = (byte)(coded >> 24);
                }
            }

            byte[] signature = Sign(image, keyBlob, layout);
            Buffer.BlockCopy(signature, 0, image, layout.SignatureOffset, layout.SignatureSize);

            using (var pe = new PEReader(new MemoryStream(image, false)))
            {
                MetadataReader md = pe.GetMetadataReader();
                if (AllConstraints(md).Any(h => IsImageSharpType(md, md.GetGenericParameterConstraint(h).Type)) || FindReturnCasts(pe, md).Count > 0)
                {
                    throw new InvalidOperationException("ImageSharp constraints or casts remain after patching.");
                }
            }

            return patches.Count + casts.Count;
        }

        // The type loader also resolves base types, implemented interfaces and field types when it loads a type, so
        // any of them referencing ImageSharp would make that type (and Assembly.GetTypes()) fail without ImageSharp.
        // Fields of ImageSharp reference types would load, but are rejected too: they are one edit away from a value
        // type, and nothing on .NET Framework needs one.
        private static void CheckTypeLayouts(MetadataReader md)
        {
            var provider = new ImageSharpReferenceProvider(md);
            foreach (TypeDefinitionHandle handle in md.TypeDefinitions)
            {
                TypeDefinition type = md.GetTypeDefinition(handle);
                if (!type.BaseType.IsNil && provider.References(type.BaseType))
                {
                    throw Layout(md, handle, "derives from a SixLabors.ImageSharp type");
                }

                foreach (InterfaceImplementationHandle implementation in type.GetInterfaceImplementations())
                {
                    if (provider.References(md.GetInterfaceImplementation(implementation).Interface))
                    {
                        throw Layout(md, handle, "implements a SixLabors.ImageSharp interface");
                    }
                }

                foreach (FieldDefinitionHandle fieldHandle in type.GetFields())
                {
                    FieldDefinition field = md.GetFieldDefinition(fieldHandle);
                    if (field.DecodeSignature(provider, null))
                    {
                        throw Layout(md, handle, string.Format("has field '{0}' of a SixLabors.ImageSharp type (a lambda or local function capturing an ImageSharp value creates such a field)", md.GetString(field.Name)));
                    }
                }
            }
        }

        private static Exception Layout(MetadataReader md, TypeDefinitionHandle type, string problem)
        {
            return new InvalidOperationException(string.Format(
                "type {0} {1}. On .NET Framework that makes the type fail to load without ImageSharp; keep ImageSharp types in method bodies and signatures only.",
                Describe(md, type), problem));
        }

        // Decodes a type signature to "does it mention a SixLabors.ImageSharp type anywhere".
        private sealed class ImageSharpReferenceProvider : ISignatureTypeProvider<bool, object>
        {
            private readonly MetadataReader md;

            public ImageSharpReferenceProvider(MetadataReader md)
            {
                this.md = md;
            }

            public bool References(EntityHandle type)
            {
                switch (type.Kind)
                {
                    case HandleKind.TypeReference:
                        return GetTypeFromReference(md, (TypeReferenceHandle)type, 0);
                    case HandleKind.TypeSpecification:
                        return md.GetTypeSpecification((TypeSpecificationHandle)type).DecodeSignature(this, null);
                    default:
                        return false;
                }
            }

            public bool GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => IsImageSharpType(reader, handle);
            public bool GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => false;
            public bool GetTypeFromSpecification(MetadataReader reader, object genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
            public bool GetPrimitiveType(PrimitiveTypeCode typeCode) => false;
            public bool GetGenericInstantiation(bool genericType, System.Collections.Immutable.ImmutableArray<bool> typeArguments) => genericType || typeArguments.Contains(true);
            public bool GetArrayType(bool elementType, ArrayShape shape) => elementType;
            public bool GetSZArrayType(bool elementType) => elementType;
            public bool GetByReferenceType(bool elementType) => elementType;
            public bool GetPointerType(bool elementType) => elementType;
            public bool GetPinnedType(bool elementType) => elementType;
            public bool GetModifiedType(bool modifier, bool unmodifiedType, bool isRequired) => modifier || unmodifiedType;
            public bool GetGenericMethodParameter(object genericContext, int index) => false;
            public bool GetGenericTypeParameter(object genericContext, int index) => false;
            public bool GetFunctionPointerType(MethodSignature<bool> signature) => signature.ReturnType || signature.ParameterTypes.Contains(true);
        }

        // Offsets of the "castclass <ImageSharp generic type>" that follows "call LoadAs" in the generic Load methods.
        private static List<int> FindReturnCasts(PEReader pe, MetadataReader md)
        {
            var offsets = new List<int>();
            int loadAsToken = FindLoadAs(md);
            foreach (MethodDefinitionHandle handle in md.MethodDefinitions)
            {
                MethodDefinition method = md.GetMethodDefinition(handle);
                if (loadAsToken == 0 || method.RelativeVirtualAddress == 0 || method.GetGenericParameters().Count != 1 || !IsLoaderMethod(md, handle))
                {
                    continue;
                }

                int bodyOffset = RvaToOffset(pe.PEHeaders, method.RelativeVirtualAddress);
                MethodBodyBlock body = pe.GetMethodBody(method.RelativeVirtualAddress);
                int headerSize = (pe.GetEntireImage().GetContent()[bodyOffset] & 3) == 2 ? 1 : 12; // tiny or fat header
                byte[] il = body.GetILBytes();

                // "call LoadAs" immediately followed by "castclass <ImageSharp generic type>". The call token pins
                // the match to the one cast this tool is meant to remove, in Debug and Release IL alike.
                for (int i = 0; i + 10 <= il.Length; i++)
                {
                    if (il[i] != 0x28 || il[i + 5] != 0x74 || BitConverter.ToInt32(il, i + 1) != loadAsToken)
                    {
                        continue;
                    }

                    EntityHandle type = MetadataTokens.EntityHandle(BitConverter.ToInt32(il, i + 6));
                    if (type.Kind == HandleKind.TypeSpecification && IsImageSharpType(md, type))
                    {
                        offsets.Add(bodyOffset + headerSize + i + 5);
                    }
                }
            }

            return offsets;
        }

        private static int FindLoadAs(MetadataReader md)
        {
            foreach (MethodDefinitionHandle handle in md.MethodDefinitions)
            {
                MethodDefinition method = md.GetMethodDefinition(handle);
                TypeDefinition type = md.GetTypeDefinition(method.GetDeclaringType());
                if (md.StringComparer.Equals(method.Name, "LoadAs") && md.StringComparer.Equals(type.Name, LoaderType) && md.StringComparer.Equals(type.Namespace, LoaderNamespace))
                {
                    return MetadataTokens.GetToken(handle);
                }
            }

            return 0;
        }

        private static int RvaToOffset(PEHeaders headers, int rva)
        {
            foreach (SectionHeader section in headers.SectionHeaders)
            {
                if (rva >= section.VirtualAddress && rva < section.VirtualAddress + section.SizeOfRawData)
                {
                    return rva - section.VirtualAddress + section.PointerToRawData;
                }
            }

            throw new InvalidOperationException(string.Format("RVA 0x{0:X} is outside every section.", rva));
        }

        private static IEnumerable<GenericParameterConstraintHandle> AllConstraints(MetadataReader md)
        {
            int count = md.GetTableRowCount(TableIndex.GenericParamConstraint);
            for (int row = 1; row <= count; row++)
            {
                yield return MetadataTokens.GenericParameterConstraintHandle(row);
            }
        }

        private static int FindSystemObject(MetadataReader md)
        {
            foreach (TypeReferenceHandle handle in md.TypeReferences)
            {
                TypeReference type = md.GetTypeReference(handle);
                if (md.StringComparer.Equals(type.Name, "Object") && md.StringComparer.Equals(type.Namespace, "System")
                    && type.ResolutionScope.Kind == HandleKind.AssemblyReference
                    && md.StringComparer.Equals(md.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name, "mscorlib"))
                {
                    return MetadataTokens.GetToken(handle);
                }
            }

            throw new InvalidOperationException("no TypeRef to [mscorlib]System.Object found.");
        }

        private static bool IsLoaderMethod(MetadataReader md, EntityHandle parent)
        {
            if (parent.Kind != HandleKind.MethodDefinition)
            {
                return false;
            }

            MethodDefinition method = md.GetMethodDefinition((MethodDefinitionHandle)parent);
            TypeDefinition type = md.GetTypeDefinition(method.GetDeclaringType());
            return md.StringComparer.Equals(method.Name, "Load")
                && md.StringComparer.Equals(type.Name, LoaderType)
                && md.StringComparer.Equals(type.Namespace, LoaderNamespace);
        }

        private static string Describe(MetadataReader md, EntityHandle parent)
        {
            if (parent.Kind == HandleKind.MethodDefinition)
            {
                MethodDefinition method = md.GetMethodDefinition((MethodDefinitionHandle)parent);
                TypeDefinition type = md.GetTypeDefinition(method.GetDeclaringType());
                return md.GetString(type.Namespace) + "." + md.GetString(type.Name) + "." + md.GetString(method.Name);
            }

            TypeDefinition definition = md.GetTypeDefinition((TypeDefinitionHandle)parent);
            return md.GetString(definition.Namespace) + "." + md.GetString(definition.Name);
        }

        // True when the constraint type is, or is an instantiation of, a type from SixLabors.ImageSharp.
        private static bool IsImageSharpType(MetadataReader md, EntityHandle type)
        {
            if (type.Kind == HandleKind.TypeSpecification)
            {
                BlobReader blob = md.GetBlobReader(md.GetTypeSpecification((TypeSpecificationHandle)type).Signature);
                if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
                {
                    return false;
                }

                blob.ReadSignatureTypeCode(); // CLASS or VALUETYPE
                type = blob.ReadTypeHandle();
            }

            if (type.Kind != HandleKind.TypeReference)
            {
                return false;
            }

            EntityHandle scope = md.GetTypeReference((TypeReferenceHandle)type).ResolutionScope;
            while (scope.Kind == HandleKind.TypeReference)
            {
                scope = md.GetTypeReference((TypeReferenceHandle)scope).ResolutionScope;
            }

            return scope.Kind == HandleKind.AssemblyReference
                && md.StringComparer.Equals(md.GetAssemblyReference((AssemblyReferenceHandle)scope).Name, ImageSharpAssembly);
        }

        private sealed class SigningLayout
        {
            public int ChecksumOffset;
            public int SecurityDirectoryOffset;
            public int HeadersEnd;      // end of the section table (the headers' alignment padding is not signed)
            public int SectionsStart;   // SizeOfHeaders
            public int SignatureOffset;
            public int SignatureSize;
            public HashAlgorithmName HashAlgorithm;

            public static SigningLayout Read(MetadataReader md, PEHeaders headers)
            {
                int signatureOffset;
                if ((headers.CorHeader.Flags & CorFlags.StrongNameSigned) == 0 || !headers.TryGetDirectoryOffset(headers.CorHeader.StrongNameSignatureDirectory, out signatureOffset))
                {
                    throw new InvalidOperationException("the assembly is not strong-name signed.");
                }

                // The signature hash algorithm is the one in the public key blob (PUBLICKEYBLOB header: SigAlgID, HashAlgID, ...).
                byte[] publicKey = md.GetBlobBytes(md.GetAssemblyDefinition().PublicKey);
                uint hashAlgId = publicKey.Length >= 12 ? BitConverter.ToUInt32(publicKey, 4) : 0;
                HashAlgorithmName hashAlgorithm;
                switch (hashAlgId)
                {
                    case 0x8004: hashAlgorithm = HashAlgorithmName.SHA1; break;
                    case 0x800C: hashAlgorithm = HashAlgorithmName.SHA256; break;
                    case 0x800D: hashAlgorithm = HashAlgorithmName.SHA384; break;
                    case 0x800E: hashAlgorithm = HashAlgorithmName.SHA512; break;
                    default: throw new InvalidOperationException(string.Format("unsupported strong-name hash algorithm 0x{0:X}.", hashAlgId));
                }

                return new SigningLayout
                {
                    ChecksumOffset = headers.PEHeaderStartOffset + 64,
                    SecurityDirectoryOffset = headers.PEHeaderStartOffset + (headers.PEHeader.Magic == PEMagic.PE32Plus ? 112 : 96) + (4 * 8),
                    HeadersEnd = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader + (headers.SectionHeaders.Length * 40),
                    SectionsStart = headers.PEHeader.SizeOfHeaders,
                    SignatureOffset = signatureOffset,
                    SignatureSize = headers.CorHeader.StrongNameSignatureDirectory.Size,
                    HashAlgorithm = hashAlgorithm,
                };
            }
        }

        // Strong-name signature, as the C# compiler computes it: the hash of the PE headers without their alignment
        // padding and with the checksum and security (Authenticode) directory entry zeroed, followed by the section
        // data without the signature blob; signed with RSA PKCS#1 and stored little-endian.
        private static byte[] Sign(byte[] image, byte[] keyBlob, SigningLayout layout)
        {
            if (layout.SignatureOffset < layout.SectionsStart || layout.SignatureOffset + layout.SignatureSize > image.Length)
            {
                throw new InvalidOperationException("unexpected strong-name signature location.");
            }

            byte[] peHeaders = new byte[layout.HeadersEnd];
            Buffer.BlockCopy(image, 0, peHeaders, 0, peHeaders.Length);
            Array.Clear(peHeaders, layout.ChecksumOffset, 4);
            Array.Clear(peHeaders, layout.SecurityDirectoryOffset, 8);
            HashAlgorithmName name = layout.HashAlgorithm;

            byte[] hash;
            using (IncrementalHash hasher = IncrementalHash.CreateHash(name))
            {
                hasher.AppendData(peHeaders);
                hasher.AppendData(image, layout.SectionsStart, layout.SignatureOffset - layout.SectionsStart);
                int afterSignature = layout.SignatureOffset + layout.SignatureSize;
                hasher.AppendData(image, afterSignature, image.Length - afterSignature);
                hash = hasher.GetHashAndReset();
            }

            byte[] signature;
            RSAParameters key;
            using (var csp = new RSACryptoServiceProvider())
            {
                // The .snk is a CryptoAPI private key blob for the signature key; read it here and sign with a
                // plain RSA object (signing with the CSP itself fails for signature keys: "Keyset does not exist").
                csp.ImportCspBlob(keyBlob);
                if (csp.PublicOnly)
                {
                    throw new InvalidOperationException("the key file has no private key.");
                }

                key = csp.ExportParameters(true);
            }

            using (RSA rsa = RSA.Create())
            {
                rsa.ImportParameters(key);
                signature = rsa.SignHash(hash, name, RSASignaturePadding.Pkcs1);
            }

            if (signature.Length != layout.SignatureSize)
            {
                throw new InvalidOperationException("the signature size does not match the reserved space.");
            }

            Array.Reverse(signature);
            return signature;
        }
    }
}
