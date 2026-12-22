package local.simplevideoeditor;

import android.app.Activity;
import android.content.Intent;
import android.net.Uri;
import android.os.Bundle;
import android.os.Message;
import android.os.Messenger;
import android.os.RemoteException;
import java.io.IOException;
import java.io.InputStream;

/**
 * Another app, with none of this one's rights. Reads the video it is given and answers with its length, or -1 if it may not.
 * In Java, because the language that everything else here is written in only comes with the app that is being tested.
 */
public class Receiver extends Activity {
    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        Intent intent = getIntent();
        Uri video = intent.getParcelableExtra(Intent.EXTRA_STREAM);
        int length = 0;
        try (InputStream in = getContentResolver().openInputStream(video)) {
            byte[] some = new byte[65536];
            for (int n; (n = in.read(some)) > 0; ) length += n;
        } catch (IOException | RuntimeException e) {
            length = -1;
        }
        Messenger answer = intent.getParcelableExtra("answer");
        try {
            if (answer != null) answer.send(Message.obtain(null, 0, length, android.os.Process.myUid()));
        } catch (RemoteException e) {
            // Nobody is waiting any more.
        }
        finish();
    }
}
