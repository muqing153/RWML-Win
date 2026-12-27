import java.nio.file.Path;

// Load RWX's own DLLs before LWJGL or the JDK can resolve a different FreeType.
public final class RwxMain {
    public static void main(String[] args) throws Exception {
        for (String name : new String[]{"freetype.dll", "librocket64.dll", "RWXConnector.dll"}) {
            System.load(Path.of(name).toAbsolutePath().toString());
        }
        Class.forName("com.corrodinggames.rts.java.Main")
            .getMethod("main", String[].class).invoke(null, (Object) args);
    }
}
