using System;
using System.IO;
using System.Diagnostics;
using System.Configuration;
using System.Linq;

public class RespaldoAutomatico
{
    private static readonly string ServidorSQL = ConfigurationManager.AppSettings["ServidorSQL"];
    private static readonly string RutaBase = ConfigurationManager.AppSettings["RutaBase"];
    private static readonly int DiasGuardar = int.Parse(ConfigurationManager.AppSettings["DiasGuardar"] ?? "7");
    private static readonly string UsuarioSQL = "sa";
    private static readonly string PasswordSQL = "Compac1";

    public static void Main()
    {
        Console.WriteLine("╔══════════════════════════════════════════╗");
        Console.WriteLine("║   RESPALDO AUTOMÁTICO DE BASES DE DATOS  ║");
        Console.WriteLine("╚══════════════════════════════════════════╝\n");

        try
        {
            string fecha = DateTime.Now.ToString("yyyyMMdd");
            string carpetaLocal = Path.Combine(RutaBase, $"Respaldo_{fecha}");
            string archivoZip = Path.Combine(RutaBase, $"Backup_{fecha}.zip");

            // Crear carpeta local
            if (!Directory.Exists(carpetaLocal))
                Directory.CreateDirectory(carpetaLocal);

            Console.WriteLine($"Carpeta local: {carpetaLocal}");
            Console.WriteLine($"Servidor: {ServidorSQL}");
            Console.WriteLine($"Fecha: {DateTime.Now:dd/MM/yyyy HH:mm:ss}\n");

            // PASO 1: Contar bases de datos
            Console.Write("Contando bases de datos... ");
            int totalBases = ContarBasesDatos();
            Console.WriteLine($"{totalBases} encontradas\n");

            // PASO 2: Generar script y ejecutar en servidor
            Console.WriteLine("Ejecutando respaldo en el servidor...");
            string scriptSQL = GenerarScriptBackup(fecha);
            string scriptFile = Path.GetTempFileName() + ".sql";
            File.WriteAllText(scriptFile, scriptSQL);

            string sqlCmdPath = BuscarSqlCmd();
            if (string.IsNullOrEmpty(sqlCmdPath))
            {
                Console.WriteLine("Error: No se encontró SQLCMD.EXE");
                return;
            }

            // Ejecutar script
            ProcessStartInfo startInfo = new ProcessStartInfo
            {
                FileName = sqlCmdPath,
                Arguments = $"-S {ServidorSQL} -U {UsuarioSQL} -P {PasswordSQL} -i \"{scriptFile}\" -h-1",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using (Process process = new Process { StartInfo = startInfo })
            {
                process.Start();
                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();

                if (process.ExitCode != 0)
                {
                    Console.WriteLine("Error en el respaldo del servidor");
                    if (!string.IsNullOrEmpty(error))
                        Console.WriteLine($"   Detalle: {error}");
                    return;
                }
            }

            File.Delete(scriptFile);
            Console.WriteLine("Respaldo completado en el servidor\n");

            // PASO 3: Copiar archivos del servidor
            Console.WriteLine("Copiando archivos del servidor...");
            string rutaRed = $@"\\192.168.15.3\BackupsCompac\Respaldo {fecha}\";

            if (!Directory.Exists(rutaRed))
            {
                Console.WriteLine("No se puede acceder a la carpeta de red");
                Console.WriteLine($"   Ruta: {rutaRed}");
                Console.WriteLine("\nPara solucionar:");
                Console.WriteLine("   1. En el servidor, comparte D:\\BackupsCompac como 'BackupsCompac'");
                Console.WriteLine("   2. Permisos de lectura/escritura para Todos");
                return;
            }

            string[] archivos = Directory.GetFiles(rutaRed, "*.bak");
            long totalBytesBackups = 0;

            foreach (string archivo in archivos)
            {
                string nombreArchivo = Path.GetFileName(archivo);
                string destino = Path.Combine(carpetaLocal, nombreArchivo);
                File.Copy(archivo, destino, true);

                FileInfo info = new FileInfo(destino);
                totalBytesBackups += info.Length;

                Console.WriteLine($"    {nombreArchivo} ({info.Length / 1024 / 1024} MB)");
            }

            Console.WriteLine($"\n Total respaldos: {archivos.Length} archivos");
            Console.WriteLine($" Tamaño total: {totalBytesBackups / 1024 / 1024} MB\n");

            // PASO 4: Comprimir
            Console.Write(" Comprimiendo respaldo... ");

            if (File.Exists(archivoZip))
                File.Delete(archivoZip);

            System.IO.Compression.ZipFile.CreateFromDirectory(carpetaLocal, archivoZip);

            FileInfo zipInfo = new FileInfo(archivoZip);
            Console.WriteLine("✔");
            Console.WriteLine($"   ZIP: {zipInfo.Name} ({zipInfo.Length / 1024 / 1024:F2} MB)");
            Console.WriteLine($"   Carpeta: {carpetaLocal} ({totalBytesBackups / 1024 / 1024} MB)");
            Console.WriteLine($"   Relación compresión: {(zipInfo.Length * 100 / totalBytesBackups):F1}%\n");

            // PASO 5: Limpiar respaldos antiguos
            LimpiarRespaldosAntiguos();

            Console.WriteLine("╔══════════════════════════════════════════╗");
            Console.WriteLine("║       PROCESO COMPLETADO EXITOSAMENTE    ║");
            Console.WriteLine("╚══════════════════════════════════════════╝");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"\n ERROR: {ex.Message}");
        }

        Console.WriteLine("\nPresione cualquier tecla para salir...");
        Console.ReadKey();
    }

    static int ContarBasesDatos()
    {
        try
        {
            string sqlCmdPath = BuscarSqlCmd();
            if (string.IsNullOrEmpty(sqlCmdPath))
                return 0;

            string query = @"
                SET NOCOUNT ON;
                SELECT COUNT(*) FROM sys.databases 
                WHERE name NOT IN ('tempdb') AND state = 0";

            string scriptFile = Path.GetTempFileName() + ".sql";
            File.WriteAllText(scriptFile, query);

            ProcessStartInfo startInfo = new ProcessStartInfo
            {
                FileName = sqlCmdPath,
                Arguments = $"-S {ServidorSQL} -U {UsuarioSQL} -P {PasswordSQL} -i \"{scriptFile}\" -h-1",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using (Process process = new Process { StartInfo = startInfo })
            {
                process.Start();
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit();

                File.Delete(scriptFile);

                if (process.ExitCode == 0 && int.TryParse(output.Trim(), out int count))
                    return count;
            }
        }
        catch { }

        return 0;
    }

    static string GenerarScriptBackup(string fecha)
    {
        return $@"
SET NOCOUNT ON;
DECLARE @Date NVARCHAR(10) = '{fecha}'
DECLARE @BackupPath NVARCHAR(255) = 'D:\BackupsCompac\Respaldo ' + @Date + '\'
DECLARE @DBName NVARCHAR(255)
DECLARE @BackupFile NVARCHAR(255)
DECLARE @SQL NVARCHAR(MAX)

-- Crear la carpeta
EXEC master.dbo.xp_create_subdir @BackupPath

DECLARE db_cursor CURSOR FOR 
SELECT name FROM sys.databases 
WHERE name NOT IN ('tempdb') AND state = 0

OPEN db_cursor
FETCH NEXT FROM db_cursor INTO @DBName

WHILE @@FETCH_STATUS = 0
BEGIN
    SET @BackupFile = @BackupPath + @DBName + '_' + @Date + '.bak'
    SET @SQL = 'BACKUP DATABASE [' + @DBName + '] TO DISK = ''' + @BackupFile + ''' WITH INIT, COMPRESSION'
    EXEC sp_executesql @SQL
    FETCH NEXT FROM db_cursor INTO @DBName
END

CLOSE db_cursor
DEALLOCATE db_cursor
";
    }

    static string BuscarSqlCmd()
    {
        string[] posiblesPaths = {
            @"C:\Program Files\Microsoft SQL Server\150\Tools\Binn\SQLCMD.EXE",
            @"C:\Program Files\Microsoft SQL Server\140\Tools\Binn\SQLCMD.EXE",
            @"C:\Program Files\Microsoft SQL Server\130\Tools\Binn\SQLCMD.EXE",
            @"C:\Program Files\Microsoft SQL Server\120\Tools\Binn\SQLCMD.EXE",
            @"C:\Program Files\Microsoft SQL Server\110\Tools\Binn\SQLCMD.EXE",
            @"C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\170\Tools\Binn\SQLCMD.EXE"
        };

        foreach (string path in posiblesPaths)
        {
            if (File.Exists(path))
                return path;
        }

        return null;
    }

    static void LimpiarRespaldosAntiguos()
    {
        try
        {
            if (!Directory.Exists(RutaBase)) return;

            var archivos = Directory.GetFiles(RutaBase, "Backup_*.zip")
                           .Concat(Directory.GetDirectories(RutaBase, "Respaldo_*"))
                           .ToList();

            DateTime limite = DateTime.Now.AddDays(-DiasGuardar);
            int countArchivos = 0;
            int countCarpetas = 0;

            foreach (string item in archivos)
            {
                try
                {
                    if (Directory.Exists(item))
                    {
                        DirectoryInfo dir = new DirectoryInfo(item);
                        if (dir.CreationTime < limite)
                        {
                            Directory.Delete(item, true);
                            countCarpetas++;
                        }
                    }
                    else if (File.Exists(item))
                    {
                        FileInfo file = new FileInfo(item);
                        if (file.CreationTime < limite)
                        {
                            file.Delete();
                            countArchivos++;
                        }
                    }
                }
                catch { }
            }

            if (countArchivos > 0 || countCarpetas > 0)
            {
                Console.WriteLine($" Limpieza: {countCarpetas} carpetas y {countArchivos} ZIPs antiguos eliminados");
            }
        }
        catch { }
    }
}