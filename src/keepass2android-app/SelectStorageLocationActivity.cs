// This file is part of Keepass2Android, Copyright 2025 Philipp Crocoll.
//
//   Keepass2Android is free software: you can redistribute it and/or modify
//   it under the terms of the GNU General Public License as published by
//   the Free Software Foundation, either version 3 of the License, or
//   (at your option) any later version.
//
//   Keepass2Android is distributed in the hope that it will be useful,
//   but WITHOUT ANY WARRANTY; without even the implied warranty of
//   MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
//   GNU General Public License for more details.
//
//   You should have received a copy of the GNU General Public License
//   along with Keepass2Android.  If not, see <http://www.gnu.org/licenses/>.

using System;
using System.Collections.Generic;
using System.Linq;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Preferences;
using Android.Provider;
using Android.Widget;
using Google.Android.Material.Dialog;
using KeePassLib.Serialization;
using KeePassLib.Utility;
using keepass2android.Io;
using keepass2android.Utils;
using keepass2android;

namespace keepass2android
{
  [Activity(Label = "", Theme = "@style/Kp2aTheme_BlueActionBar")]
  public class SelectStorageLocationActivity : SelectStorageLocationActivityBase, IDialogInterfaceOnDismissListener
  {
    private ActivityDesign _design;

    private const string BundleKeySelectedIoc = "BundleKeySelectedIoc";
    //file to be returned after the user was asked for access to the containing folder
    private const string StateKeyFolderAccessIoc = "FolderAccessIoc";
    private const string StateKeyFolderPickerActive = "FolderPickerActive";
    private const string PrefKeyFolderAccessDeclinedUris = "folder_access_declined_uris";
    private const string ExternalStorageAuthority = "com.android.externalstorage.documents";

    private const int RequestCodeSelectContainingFolder = 33717;


    public const string ExtraKeyWritableRequirements = "EXTRA_KEY_WRITABLE_REQUIREMENTS";

    public SelectStorageLocationActivity() : base(App.Kp2a)
    {
      _design = new ActivityDesign(this);
    }

    protected override void OnCreate(Bundle bundle)
    {
      _design.ApplyTheme();
      base.OnCreate(bundle);




      Kp2aLog.Log("SelectStorageLocationActivity.OnCreate");


      if (IsStorageSelectionForSave)
      {
        throw new Exception("save is not yet implemented. In StartSelectFile, no handler for onCreate is passed.");
      }

      bool allowThirdPartyGet = Intent.GetBooleanExtra(FileStorageSelectionActivity.AllowThirdPartyAppGet, false);
      bool allowThirdPartySend = Intent.GetBooleanExtra(FileStorageSelectionActivity.AllowThirdPartyAppSend, false);

      bool isRecreated = false;
      if (bundle == null)
        State = new Bundle();
      else
      {
        State = (Bundle)bundle.Clone();
        var selectedIocString = bundle.GetString(BundleKeySelectedIoc, null);
        if (selectedIocString != null)
          _selectedIoc = IOConnectionInfo.UnserializeFromString(selectedIocString);
        isRecreated = true;
      }

      //todo: handle orientation change while dialog is shown

      if (!isRecreated)
      {
        StartFileStorageSelection(RequestCodeFileStorageSelectionForPrimarySelect, allowThirdPartyGet, allowThirdPartySend);
      }
      else if (State.ContainsKey(StateKeyFolderAccessIoc) && !State.GetBoolean(StateKeyFolderPickerActive))
      {
        //the dialog was closed when the activity was destroyed
        ShowFolderAccessDialog(IOConnectionInfo.UnserializeFromString(State.GetString(StateKeyFolderAccessIoc)));
      }


    }

    protected Bundle State { get; set; }

    protected override void ShowErrorToast(string text)
    {
      App.Kp2a.ShowMessage(this, text, MessageSeverity.Error);
    }

    protected override void ShowInvalidSchemeMessage(string dataString)
    {
      App.Kp2a.ShowMessage(this, Resources.GetString(Resource.String.unknown_uri_scheme, new Java.Lang.Object[] { dataString }),
                                      MessageSeverity.Error);
    }

    protected override string IntentToFilename(Intent data)
    {
      return Util.IntentToFilename(data, this);
    }

    protected override void SetIoConnectionFromIntent(IOConnectionInfo ioc, Intent data)
    {
      Util.SetIoConnectionFromIntent(ioc, data);
    }

    protected override Result ExitFileStorageSelectionOk
    {
      get { return KeePass.ExitFileStorageSelectionOk; }
    }

    protected override void StartSelectFile(bool isForSave, int browseRequestCode, string protocolId)
    {
      FileSelectHelper fileSelectHelper = new FileSelectHelper(this, isForSave, true, browseRequestCode);
      fileSelectHelper.OnOpen += (sender, ioc) =>
      {
        IocSelected(ioc, browseRequestCode);
      };
      fileSelectHelper.OnCancel += (sender, args) =>
      {
        ReturnCancel();
      };

      App.Kp2a.GetFileStorage(protocolId).StartSelectFile(new FileStorageSetupInitiatorActivity(this,
                                                                                                            OnActivityResult,
                                                                                                            s => fileSelectHelper.PerformManualFileSelect(s)
                                                                          ), isForSave, browseRequestCode, protocolId);
    }

    protected override void ShowAndroidBrowseDialog(int requestCode, bool isForSave, bool tryGetPermanentAccess)
    {
      Util.ShowBrowseDialog(this, requestCode, isForSave, tryGetPermanentAccess);
    }

    protected override bool IsStorageSelectionForSave
    {
      get { return Intent.GetBooleanExtra(FileStorageSetupDefs.ExtraIsForSave, false); }
    }


    protected override void OnSaveInstanceState(Bundle outState)
    {
      base.OnSaveInstanceState(outState);

      outState.PutAll(State);
      if (_selectedIoc != null)
        outState.PutString(BundleKeySelectedIoc, IOConnectionInfo.SerializeToString(_selectedIoc));
    }

    protected override void OnResume()
    {
      base.OnResume();
      _design.ReapplyTheme();
    }


    protected override void ReturnCancel()
    {
      SetResult(Result.Canceled);
      Finish();
    }

    protected override void ReturnOk(IOConnectionInfo ioc)
    {
      if (ShouldAskForFolderAccess(ioc))
        ShowFolderAccessDialog(ioc);
      else
        FinishWithResult(ioc);
    }

    /// <summary>
    /// Android revokes the permission for a document when another app (e.g. a sync tool) replaces the file.
    /// Permissions for the containing folder survive this, see TreeDocumentAccess.
    /// </summary>
    private bool ShouldAskForFolderAccess(IOConnectionInfo ioc)
    {
      if (!ioc.Path.StartsWith("content://"))
        return false;

      var uri = Android.Net.Uri.Parse(ioc.Path);
      //other providers don't necessarily have document ids which are based on the path
      if (uri.Authority != ExternalStorageAuthority)
        return false;
      if (TreeDocumentAccess.IsTreeUri(uri) || TreeDocumentAccess.HasCoveringTreePermission(ContentResolver, uri))
        return false;

      return !GetFolderAccessDeclinedUris().Contains(ioc.Path);
    }

    private ICollection<string> GetFolderAccessDeclinedUris()
    {
      return PreferenceManager.GetDefaultSharedPreferences(this)
        .GetStringSet(PrefKeyFolderAccessDeclinedUris, null) ?? new List<string>();
    }

    private void ShowFolderAccessDialog(IOConnectionInfo ioc)
    {
      State.PutString(StateKeyFolderAccessIoc, IOConnectionInfo.SerializeToString(ioc));

      new MaterialAlertDialogBuilder(this)
        .SetTitle(Resource.String.DocumentTreeAccess_title)
        .SetMessage(Resource.String.DocumentTreeAccess_message)
        .SetCancelable(false)
        .SetPositiveButton(Resource.String.DocumentTreeAccess_grant, (sender, args) => StartFolderPicker(ioc))
        .SetNegativeButton(Resource.String.DocumentTreeAccess_not_now, (sender, args) =>
        {
          //create a new collection: the one returned by GetStringSet must not be modified
          var declinedUris = GetFolderAccessDeclinedUris().Append(ioc.Path).ToList();
          PreferenceManager.GetDefaultSharedPreferences(this).Edit()
            .PutStringSet(PrefKeyFolderAccessDeclinedUris, declinedUris)
            .Apply();
          FinishWithResult(ioc);
        })
        .Show();
    }

    private void StartFolderPicker(IOConnectionInfo ioc)
    {
      Intent intent = new Intent(Intent.ActionOpenDocumentTree);
      //let the picker start in the folder containing the file
      if ((int)Build.VERSION.SdkInt >= 26)
        intent.PutExtra(DocumentsContract.ExtraInitialUri, Android.Net.Uri.Parse(ioc.Path));

      try
      {
        State.PutBoolean(StateKeyFolderPickerActive, true);
        StartActivityForResult(intent, RequestCodeSelectContainingFolder);
      }
      catch (ActivityNotFoundException e)
      {
        Kp2aLog.LogUnexpectedError(e);
        FinishWithResult(ioc);
      }
    }

    private void OnFolderPickerResult(Result resultCode, Intent data)
    {
      var ioc = IOConnectionInfo.UnserializeFromString(State.GetString(StateKeyFolderAccessIoc));
      var folderUri = data?.Data;

      if (resultCode == Result.Ok && folderUri != null)
      {
        bool wasPersistedBefore = ContentResolver.PersistedUriPermissions.Any(p => folderUri.Equals(p.Uri));

        if (IoUtil.TryTakePersistablePermissions(ContentResolver, folderUri)
            && !TreeDocumentAccess.HasCoveringTreePermission(ContentResolver, Android.Net.Uri.Parse(ioc.Path)))
        {
          //don't keep access to a folder we don't need, unless it was already granted for another file
          if (!wasPersistedBefore)
          {
            ContentResolver.ReleasePersistableUriPermission(folderUri,
              ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
          }
          Toast.MakeText(this, Resource.String.DocumentTreeAccess_wrong_folder, ToastLength.Long).Show();
        }
      }

      //the file itself was selected successfully, so return it even if folder access was not granted
      FinishWithResult(ioc);
    }

    private void FinishWithResult(IOConnectionInfo ioc)
    {
      Intent intent = new Intent();
      Util.PutIoConnectionToIntent(ioc, intent);
      SetResult(Result.Ok, intent);
      Finish();
    }

    protected override void ShowAlertDialog(string message, EventHandler<DialogClickEventArgs> onOk, EventHandler<DialogClickEventArgs> onCancel)
    {
      new
              MaterialAlertDialogBuilder(this)
              .SetPositiveButton(Android.Resource.String.Ok, onOk)
              .SetMessage(message)
              .SetCancelable(false)
              .SetNegativeButton(Android.Resource.String.Cancel, onCancel)
              .Create()
              .Show();

    }

    protected override WritableRequirements RequestedWritableRequirements
    {
      get { return (WritableRequirements)Intent.GetIntExtra(ExtraKeyWritableRequirements, (int)WritableRequirements.ReadOnly); }
    }



    protected override void PerformCopy(Func<Action> copyAndReturnPostExecute)
    {

      new SimpleLoadingDialog(this, GetString(Resource.String.CopyingFile), false,
                            copyAndReturnPostExecute
          ).Execute();
    }

    protected override void StartFileStorageSelection(int requestCode, bool allowThirdPartyGet,
                                                      bool allowThirdPartySend)
    {
#if !EXCLUDE_FILECHOOSER

      Intent intent = new Intent(this, typeof(FileStorageSelectionActivity));
      intent.PutExtra(FileStorageSelectionActivity.AllowThirdPartyAppGet, allowThirdPartyGet);
      intent.PutExtra(FileStorageSelectionActivity.AllowThirdPartyAppSend, allowThirdPartySend);

      StartActivityForResult(intent, requestCode);
#else
			App.Kp2a.ShowMessage(this, "File chooser is excluded!",  MessageSeverity.Error);
#endif
    }

    protected override void StartFileChooser(string defaultPath, int requestCode, bool forSave)
    {
      new FileSelectHelper(this, forSave, true, requestCode).StartFileChooser(defaultPath);
    }



    public void OnDismiss(IDialogInterface dialog)
    {
      //			ReturnCancel();
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent data)
    {
      Kp2aLog.Log("onAR");
      if (requestCode == RequestCodeSelectContainingFolder)
      {
        OnFolderPickerResult(resultCode, data);
        return;
      }
      base.OnActivityResult(requestCode, resultCode, data);
    }

  }


}